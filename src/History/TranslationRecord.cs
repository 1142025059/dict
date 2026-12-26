using System;

namespace Dict.History
{
    public sealed class TranslationRecord
    {
        public string Id;
        public long CreatedAtUtcTicks;
        public string SourceLanguage;
        public string TargetLanguage;
        public string SourceText;
        public string TargetText;
        public long ElapsedMs;

        public DateTime GetLocalTime()
        {
            try
            {
                if (CreatedAtUtcTicks <= 0 || CreatedAtUtcTicks > DateTime.MaxValue.Ticks)
                {
                    return DateTime.MinValue;
                }
                return new DateTime(CreatedAtUtcTicks, DateTimeKind.Utc).ToLocalTime();
            }
            catch
            {
                return DateTime.MinValue;
            }
        }
    }
}