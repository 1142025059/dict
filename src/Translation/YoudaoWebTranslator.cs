using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Dict.Translation
{
    /// <summary>
    /// 有道网页文本翻译适配器（非官方开放 API）。
    ///
    /// 请求流程：
    /// 1. GET https://fanyi.youdao.com/ 获取访客 Cookie；
    /// 2. GET https://dict.youdao.com/webtranslate/key 获取本次请求的密钥与 AES 参数；
    /// 3. POST https://dict.youdao.com/webtranslate 提交翻译；
    /// 4. 响应为 Base64 密文，使用 AES-128-CBC 解密为 JSON。
    ///
    /// 网页接口属于非公开接口，可能随有道前端更新而变化。
    /// 若接口失效，请优先检查上述地址、公共参数和签名算法。
    /// </summary>
    public sealed class YoudaoWebTranslator : ITranslator
    {
        private const string HomeUrl = "https://fanyi.youdao.com/";
        private const string KeyUrl = "https://dict.youdao.com/webtranslate/key";
        private const string TranslateUrl = "https://dict.youdao.com/webtranslate";
        private const string WebKeySecret = "yU5nT5dK3eZ1pI4j";
        private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36 Edg/147.0.0.0";
        private const int MaxCharacters = 5000;

        private readonly CookieContainer _cookies = new CookieContainer();
        private readonly HttpClient _http;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private bool _sessionReady;
        private bool _disposed;

        static YoudaoWebTranslator()
        {
            // .NET Framework 默认可能不启用 TLS 1.2，需显式开启。
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
        }

        public YoudaoWebTranslator()
        {
            _json.MaxJsonLength = 10 * 1024 * 1024;

            HttpClientHandler handler = new HttpClientHandler();
            handler.UseCookies = true;
            handler.CookieContainer = _cookies;
            handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

            _http = new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(20);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        }

        public string ProviderName
        {
            get { return "有道网页翻译"; }
        }

        public async Task<string> TranslateAsync(string text, string sourceLanguage)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException("YoudaoWebTranslator");
            }
            if (text == null)
            {
                throw new ArgumentNullException("text");
            }

            string input = text.Trim();
            if (input.Length == 0)
            {
                throw new ArgumentException("请输入要翻译的文本。");
            }
            if (input.Length > MaxCharacters)
            {
                throw new ArgumentException("单次最多翻译 " + MaxCharacters + " 个字符，请缩短文本后重试。");
            }

            string from = NormalizeSourceLanguage(sourceLanguage);
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await EnsureSessionAsync().ConfigureAwait(false);
                KeyInfo key = await RequestKeyAsync().ConfigureAwait(false);
                string encrypted = await RequestTranslationAsync(input, from, key.SecretKey).ConfigureAwait(false);
                return ParseTranslationResponse(encrypted, key);
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException("无法连接有道翻译服务，请检查网络后重试。", ex);
            }
            catch (TaskCanceledException ex)
            {
                throw new InvalidOperationException("请求超时，请检查网络后重试。", ex);
            }
            finally
            {
                _gate.Release();
            }
        }

        private static string NormalizeSourceLanguage(string sourceLanguage)
        {
            if (string.Equals(sourceLanguage, "ja", StringComparison.OrdinalIgnoreCase))
            {
                return "ja";
            }
            if (string.Equals(sourceLanguage, "en", StringComparison.OrdinalIgnoreCase))
            {
                return "en";
            }
            return "auto";
        }

        private async Task EnsureSessionAsync()
        {
            if (_sessionReady)
            {
                return;
            }

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, HomeUrl))
            {
                request.Headers.TryAddWithoutValidation("Referer", HomeUrl);
                using (HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new InvalidOperationException("初始化翻译会话失败（HTTP " + (int)response.StatusCode + "），请稍后重试。");
                    }
                }
            }

            CookieCollection cookies = _cookies.GetCookies(new Uri(HomeUrl));
            if (cookies == null || cookies.Count == 0)
            {
                throw new InvalidOperationException("初始化翻译会话失败，请检查网络后重试。");
            }
            _sessionReady = true;
        }

        private async Task<KeyInfo> RequestKeyAsync()
        {
            long mysticTime = CurrentMillis();
            List<KeyValuePair<string, string>> parameters = new List<KeyValuePair<string, string>>();
            parameters.Add(new KeyValuePair<string, string>("keyid", "webfanyi-key-getter-2025"));
            AddSignedParameters(parameters, WebKeySecret, mysticTime);

            string url = KeyUrl + "?" + BuildQuery(parameters);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.TryAddWithoutValidation("Referer", HomeUrl);
                using (HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new InvalidOperationException("获取翻译密钥失败（HTTP " + (int)response.StatusCode + "），请稍后重试。");
                    }

                    IDictionary<string, object> root = ParseJsonObject(body);
                    int code = ReadInt(root, "code");
                    if (code != 0)
                    {
                        throw new InvalidOperationException("获取翻译密钥失败：" + DescribeErrorCode(code));
                    }

                    IDictionary<string, object> data = GetDictionary(root, "data");
                    if (data == null)
                    {
                        throw new InvalidOperationException("获取翻译密钥失败：响应缺少 data。");
                    }

                    KeyInfo key = new KeyInfo();
                    key.SecretKey = ReadString(data, "secretKey");
                    key.AesKey = ReadString(data, "aesKey");
                    key.AesIv = ReadString(data, "aesIv");
                    if (string.IsNullOrEmpty(key.SecretKey) || string.IsNullOrEmpty(key.AesKey) || string.IsNullOrEmpty(key.AesIv))
                    {
                        throw new InvalidOperationException("获取翻译密钥失败：密钥字段不完整。");
                    }
                    return key;
                }
            }
        }

        private async Task<string> RequestTranslationAsync(string text, string from, string secretKey)
        {
            long mysticTime = CurrentMillis();
            List<KeyValuePair<string, string>> parameters = new List<KeyValuePair<string, string>>();
            parameters.Add(new KeyValuePair<string, string>("i", text));
            parameters.Add(new KeyValuePair<string, string>("from", from));
            parameters.Add(new KeyValuePair<string, string>("to", "zh-CHS"));
            parameters.Add(new KeyValuePair<string, string>("useTerm", "false"));
            parameters.Add(new KeyValuePair<string, string>("dictResult", "true"));
            parameters.Add(new KeyValuePair<string, string>("keyid", "webfanyi"));
            parameters.Add(new KeyValuePair<string, string>("noCheckPrivate", "false"));
            AddSignedParameters(parameters, secretKey, mysticTime);

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, TranslateUrl))
            {
                request.Headers.TryAddWithoutValidation("Referer", HomeUrl);
                request.Headers.TryAddWithoutValidation("Origin", "https://fanyi.youdao.com");
                request.Content = new StringContent(BuildQuery(parameters), Encoding.UTF8, "application/x-www-form-urlencoded");
                using (HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new InvalidOperationException("翻译请求失败（HTTP " + (int)response.StatusCode + "），请稍后重试。");
                    }
                    if (string.IsNullOrWhiteSpace(body))
                    {
                        throw new InvalidOperationException("翻译服务返回了空响应，请稍后重试。");
                    }
                    return body.Trim();
                }
            }
        }

        private static void AddSignedParameters(List<KeyValuePair<string, string>> parameters, string secret, long mysticTime)
        {
            string signSource = "client=fanyideskweb&mysticTime=" + mysticTime + "&product=webfanyi&key=" + secret;
            parameters.Add(new KeyValuePair<string, string>("sign", Md5Hex(signSource)));
            parameters.Add(new KeyValuePair<string, string>("client", "fanyideskweb"));
            parameters.Add(new KeyValuePair<string, string>("product", "webfanyi"));
            parameters.Add(new KeyValuePair<string, string>("appVersion", "12.0.0"));
            parameters.Add(new KeyValuePair<string, string>("vendor", "web"));
            parameters.Add(new KeyValuePair<string, string>("pointParam", "client,mysticTime,product"));
            parameters.Add(new KeyValuePair<string, string>("mysticTime", mysticTime.ToString()));
            parameters.Add(new KeyValuePair<string, string>("keyfrom", "fanyi.web"));
            parameters.Add(new KeyValuePair<string, string>("mid", "1"));
            parameters.Add(new KeyValuePair<string, string>("screen", "1"));
            parameters.Add(new KeyValuePair<string, string>("model", "1"));
            parameters.Add(new KeyValuePair<string, string>("network", "wifi"));
            parameters.Add(new KeyValuePair<string, string>("abtest", "0"));
            parameters.Add(new KeyValuePair<string, string>("yduuid", "abcdefg"));
        }

        private static string BuildQuery(List<KeyValuePair<string, string>> parameters)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < parameters.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append('&');
                }
                builder.Append(Uri.EscapeDataString(parameters[i].Key));
                builder.Append('=');
                builder.Append(Uri.EscapeDataString(parameters[i].Value ?? string.Empty));
            }
            return builder.ToString();
        }

        private static long CurrentMillis()
        {
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (long)(DateTime.UtcNow - epoch).TotalMilliseconds;
        }

        private static string Md5Hex(string value)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(value));
                StringBuilder builder = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    builder.Append(hash[i].ToString("x2"));
                }
                return builder.ToString();
            }
        }

        private string ParseTranslationResponse(string encrypted, KeyInfo key)
        {
            string plain;
            try
            {
                plain = DecryptResponse(key.AesKey, key.AesIv, encrypted);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("解析翻译响应失败，可能是服务接口已更新，请稍后重试。", ex);
            }

            IDictionary<string, object> root = ParseJsonObject(plain);
            int code = ReadInt(root, "code");
            if (code != 0)
            {
                throw new InvalidOperationException(DescribeErrorCode(code));
            }

            object[] paragraphs = root.ContainsKey("translateResult") ? root["translateResult"] as object[] : null;
            if (paragraphs == null)
            {
                throw new InvalidOperationException("翻译服务返回的结果格式异常。");
            }

            List<string> lines = new List<string>();
            for (int i = 0; i < paragraphs.Length; i++)
            {
                object[] segments = paragraphs[i] as object[];
                if (segments == null)
                {
                    continue;
                }
                StringBuilder line = new StringBuilder();
                for (int j = 0; j < segments.Length; j++)
                {
                    IDictionary<string, object> segment = segments[j] as IDictionary<string, object>;
                    if (segment != null && segment.ContainsKey("tgt") && segment["tgt"] != null)
                    {
                        line.Append(Convert.ToString(segment["tgt"]));
                    }
                }
                // 每个段落的 tgt 可能自带段落换行，统一去掉后再按 Windows 换行拼接。
                lines.Add(line.ToString().TrimEnd('\r', '\n'));
            }

            string result = string.Join(Environment.NewLine, lines.ToArray()).Trim();
            if (result.Length == 0)
            {
                throw new InvalidOperationException("翻译服务没有返回译文，请换一种表述或稍后重试。");
            }
            return result;
        }

        private static string DecryptResponse(string aesKey, string aesIv, string cipherBase64)
        {
            byte[] cipher;
            try
            {
                // 接口返回的是 URL-safe Base64，Convert.FromBase64String 需要标准 Base64。
                string normalized = cipherBase64.Trim().Replace('-', '+').Replace('_', '/');
                int remainder = normalized.Length % 4;
                if (remainder == 2)
                {
                    normalized += "==";
                }
                else if (remainder == 3)
                {
                    normalized += "=";
                }
                else if (remainder == 1)
                {
                    throw new FormatException("Base64 长度非法。");
                }
                cipher = Convert.FromBase64String(normalized);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException("翻译响应不是有效的 Base64 数据。", ex);
            }

            byte[] keyBytes;
            byte[] ivBytes;
            using (MD5 md5 = MD5.Create())
            {
                keyBytes = md5.ComputeHash(Encoding.UTF8.GetBytes(aesKey));
                ivBytes = md5.ComputeHash(Encoding.UTF8.GetBytes(aesIv));
            }

            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = keyBytes;
                aes.IV = ivBytes;

                using (MemoryStream memory = new MemoryStream(cipher))
                using (CryptoStream crypto = new CryptoStream(memory, aes.CreateDecryptor(), CryptoStreamMode.Read))
                using (StreamReader reader = new StreamReader(crypto, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        private IDictionary<string, object> ParseJsonObject(string json)
        {
            try
            {
                IDictionary<string, object> root = _json.DeserializeObject(json) as IDictionary<string, object>;
                if (root == null)
                {
                    throw new InvalidOperationException("翻译服务返回的 JSON 格式异常。");
                }
                return root;
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException("翻译服务返回了无法解析的响应。", ex);
            }
            catch (InvalidOperationException)
            {
                throw;
            }
        }

        private static IDictionary<string, object> GetDictionary(IDictionary<string, object> parent, string key)
        {
            if (parent == null || !parent.ContainsKey(key))
            {
                return null;
            }
            return parent[key] as IDictionary<string, object>;
        }

        private static string ReadString(IDictionary<string, object> data, string key)
        {
            if (data == null || !data.ContainsKey(key) || data[key] == null)
            {
                return string.Empty;
            }
            return Convert.ToString(data[key]);
        }

        private static int ReadInt(IDictionary<string, object> data, string key)
        {
            if (data == null || !data.ContainsKey(key) || data[key] == null)
            {
                return -1;
            }
            int value;
            if (int.TryParse(Convert.ToString(data[key]), out value))
            {
                return value;
            }
            return -1;
        }

        private static string DescribeErrorCode(int code)
        {
            switch (code)
            {
                case 2:
                    return "有道服务暂时繁忙，请稍后重试。";
                case 10:
                case 20:
                    return "文本过长，请缩短后重试（单次最多 " + MaxCharacters + " 个字符）。";
                case 30:
                    return "有道暂时无法翻译这段文本，请稍后重试。";
                case 40:
                    return "有道暂不支持该语种，请检查源语言选择。";
                case 50:
                    return "请求过于频繁或会话校验失败，请等待几秒后重试。";
                default:
                    return "翻译失败（错误码 " + code + "），请稍后重试。";
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _http.Dispose();
            _gate.Dispose();
        }

        private sealed class KeyInfo
        {
            public string SecretKey;
            public string AesKey;
            public string AesIv;
        }
    }
}