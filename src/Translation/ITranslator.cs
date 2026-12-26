using System;
using System.Threading.Tasks;

namespace Dict.Translation
{
    /// <summary>
    /// 翻译服务适配接口。后续接入其他服务时，实现该接口并在界面中替换即可。
    /// </summary>
    public interface ITranslator : IDisposable
    {
        string ProviderName { get; }

        /// <summary>
        /// 将文本翻译为简体中文。
        /// </summary>
        /// <param name="text">待翻译文本。</param>
        /// <param name="sourceLanguage">auto、ja 或 en。</param>
        Task<string> TranslateAsync(string text, string sourceLanguage);
    }
}