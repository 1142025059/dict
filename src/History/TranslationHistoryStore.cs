using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Dict.History
{
    /// <summary>
    /// 本地翻译历史存储：%LocalAppData%\DictTranslation\history.json。
    /// 记录按时间从旧到新保存，界面倒序展示；清理始终先删最早的记录。
    /// </summary>
    public sealed class TranslationHistoryStore
    {
        private readonly string _filePath;
        private readonly List<TranslationRecord> _records = new List<TranslationRecord>();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private bool _hadLoadError;

        public TranslationHistoryStore() : this(GetDefaultFilePath())
        {
        }

        public TranslationHistoryStore(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
            {
                throw new ArgumentException("历史文件路径不能为空。", "filePath");
            }
            _filePath = filePath;
            _json.MaxJsonLength = 64 * 1024 * 1024;
            Load();
        }

        public string FilePath
        {
            get { return _filePath; }
        }

        public int Count
        {
            get { return _records.Count; }
        }

        public static string GetDefaultFilePath()
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(baseDir))
            {
                baseDir = AppDomain.CurrentDomain.BaseDirectory;
            }
            return Path.Combine(Path.Combine(baseDir, "DictTranslation"), "history.json");
        }

        public List<TranslationRecord> GetRecords()
        {
            return new List<TranslationRecord>(_records);
        }

        public void Add(TranslationRecord record)
        {
            if (record == null)
            {
                throw new ArgumentNullException("record");
            }
            if (string.IsNullOrEmpty(record.Id))
            {
                record.Id = Guid.NewGuid().ToString("N");
            }
            _records.Add(record);
            try
            {
                Save();
            }
            catch
            {
                _records.Remove(record);
                throw;
            }
        }

        public int RemoveOldest(int count)
        {
            if (count <= 0)
            {
                return 0;
            }
            int removeCount = Math.Min(count, _records.Count);
            if (removeCount <= 0)
            {
                return 0;
            }

            List<TranslationRecord> backup = new List<TranslationRecord>(_records);
            _records.RemoveRange(0, removeCount);
            try
            {
                Save();
            }
            catch
            {
                _records.Clear();
                _records.AddRange(backup);
                throw;
            }
            return removeCount;
        }

        public bool RemoveById(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }
            int index = _records.FindIndex(delegate(TranslationRecord r)
            {
                return string.Equals(r.Id, id, StringComparison.Ordinal);
            });
            if (index < 0)
            {
                return false;
            }

            TranslationRecord removed = _records[index];
            _records.RemoveAt(index);
            try
            {
                Save();
            }
            catch
            {
                _records.Insert(index, removed);
                throw;
            }
            return true;
        }

        public void Clear()
        {
            List<TranslationRecord> backup = new List<TranslationRecord>(_records);
            _records.Clear();
            try
            {
                Save();
            }
            catch
            {
                _records.Clear();
                _records.AddRange(backup);
                throw;
            }
        }

        public long GetFileSizeBytes()
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return 0;
                }
                return new FileInfo(_filePath).Length;
            }
            catch
            {
                return 0;
            }
        }

        private void Load()
        {
            _records.Clear();
            if (!File.Exists(_filePath))
            {
                return;
            }

            string text;
            try
            {
                text = File.ReadAllText(_filePath, Encoding.UTF8);
            }
            catch
            {
                _hadLoadError = true;
                return;
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            try
            {
                IDictionary<string, object> root = _json.DeserializeObject(text) as IDictionary<string, object>;
                if (root == null || !root.ContainsKey("records"))
                {
                    _hadLoadError = true;
                    return;
                }
                object[] items = root["records"] as object[];
                if (items == null)
                {
                    _hadLoadError = true;
                    return;
                }

                for (int i = 0; i < items.Length; i++)
                {
                    IDictionary<string, object> item = items[i] as IDictionary<string, object>;
                    if (item == null)
                    {
                        continue;
                    }
                    TranslationRecord record = new TranslationRecord();
                    record.Id = ReadString(item, "id");
                    record.CreatedAtUtcTicks = ReadLong(item, "createdAtUtcTicks");
                    record.SourceLanguage = ReadString(item, "sourceLanguage");
                    record.TargetLanguage = ReadString(item, "targetLanguage");
                    record.SourceText = ReadString(item, "sourceText");
                    record.TargetText = ReadString(item, "targetText");
                    record.ElapsedMs = ReadLong(item, "elapsedMs");
                    if (string.IsNullOrEmpty(record.Id))
                    {
                        record.Id = Guid.NewGuid().ToString("N");
                    }
                    if (record.SourceText.Length == 0 && record.TargetText.Length == 0)
                    {
                        continue;
                    }
                    _records.Add(record);
                }

                _records.Sort(delegate(TranslationRecord a, TranslationRecord b)
                {
                    return a.CreatedAtUtcTicks.CompareTo(b.CreatedAtUtcTicks);
                });
            }
            catch
            {
                _records.Clear();
                _hadLoadError = true;
            }
        }

        private void Save()
        {
            string directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (_records.Count == 0)
            {
                if (File.Exists(_filePath))
                {
                    File.Delete(_filePath);
                }
                _hadLoadError = false;
                return;
            }

            if (_hadLoadError && File.Exists(_filePath))
            {
                try
                {
                    File.Copy(_filePath, _filePath + ".bak", true);
                }
                catch
                {
                    // 备份损坏文件失败不影响新数据写入。
                }
            }

            StringBuilder builder = new StringBuilder();
            builder.Append("{\"version\":1,\"records\":[");
            for (int i = 0; i < _records.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }
                AppendRecord(builder, _records[i]);
            }
            builder.Append("]}");

            string tempPath = _filePath + ".tmp";
            try
            {
                File.WriteAllText(tempPath, builder.ToString(), new UTF8Encoding(false));
                if (File.Exists(_filePath))
                {
                    try
                    {
                        File.Replace(tempPath, _filePath, null);
                    }
                    catch
                    {
                        File.Delete(_filePath);
                        File.Move(tempPath, _filePath);
                    }
                }
                else
                {
                    File.Move(tempPath, _filePath);
                }
                _hadLoadError = false;
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static void AppendRecord(StringBuilder builder, TranslationRecord record)
        {
            builder.Append("{\"id\":");
            AppendJsonString(builder, record.Id);
            builder.Append(",\"createdAtUtcTicks\":");
            builder.Append(record.CreatedAtUtcTicks);
            builder.Append(",\"sourceLanguage\":");
            AppendJsonString(builder, record.SourceLanguage);
            builder.Append(",\"targetLanguage\":");
            AppendJsonString(builder, record.TargetLanguage);
            builder.Append(",\"sourceText\":");
            AppendJsonString(builder, record.SourceText);
            builder.Append(",\"targetText\":");
            AppendJsonString(builder, record.TargetText);
            builder.Append(",\"elapsedMs\":");
            builder.Append(record.ElapsedMs);
            builder.Append('}');
        }

        private static void AppendJsonString(StringBuilder builder, string value)
        {
            builder.Append('"');
            if (value != null)
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    switch (c)
                    {
                        case '"':
                            builder.Append("\\\"");
                            break;
                        case '\\':
                            builder.Append("\\\\");
                            break;
                        case '\b':
                            builder.Append("\\b");
                            break;
                        case '\f':
                            builder.Append("\\f");
                            break;
                        case '\n':
                            builder.Append("\\n");
                            break;
                        case '\r':
                            builder.Append("\\r");
                            break;
                        case '\t':
                            builder.Append("\\t");
                            break;
                        default:
                            if (c < 0x20)
                            {
                                builder.Append("\\u");
                                builder.Append(((int)c).ToString("x4"));
                            }
                            else
                            {
                                builder.Append(c);
                            }
                            break;
                    }
                }
            }
            builder.Append('"');
        }

        private static string ReadString(IDictionary<string, object> data, string key)
        {
            object value;
            if (data.TryGetValue(key, out value) && value != null)
            {
                return Convert.ToString(value);
            }
            return string.Empty;
        }

        private static long ReadLong(IDictionary<string, object> data, string key)
        {
            object value;
            if (!data.TryGetValue(key, out value) || value == null)
            {
                return 0;
            }
            try
            {
                return Convert.ToInt64(value);
            }
            catch
            {
                return 0;
            }
        }
    }
}