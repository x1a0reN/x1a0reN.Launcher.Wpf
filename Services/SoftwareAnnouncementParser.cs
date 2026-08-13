using System;
using System.Collections.Generic;

namespace X1a0reN.Launcher.Verification
{
    internal sealed class SoftwareAnnouncementData
    {
        public string announcement_id { get; set; }
        public string title { get; set; }
        public string content { get; set; }
        public string severity { get; set; }
        public string published_at { get; set; }
        public string ends_at { get; set; }
    }

    internal static class SoftwareAnnouncementParser
    {
        internal static SoftwareAnnouncementDescriptor[] Parse(
            SoftwareAnnouncementData[] values)
        {
            if (values == null || values.Length == 0)
            {
                return new SoftwareAnnouncementDescriptor[0];
            }

            int count = Math.Min(values.Length, 20);
            var announcements = new List<SoftwareAnnouncementDescriptor>(count);
            for (int index = 0; index < count; index++)
            {
                SoftwareAnnouncementData value = values[index];
                if (value == null ||
                    string.IsNullOrWhiteSpace(value.announcement_id) ||
                    string.IsNullOrWhiteSpace(value.title) ||
                    string.IsNullOrWhiteSpace(value.content) ||
                    (value.severity != "info" &&
                     value.severity != "warning" &&
                     value.severity != "critical"))
                {
                    continue;
                }

                DateTime publishedAt;
                if (!TryParseServerTime(value.published_at, out publishedAt))
                {
                    continue;
                }

                DateTime endsAt;
                DateTime? parsedEndsAt = TryParseServerTime(
                    value.ends_at,
                    out endsAt)
                    ? endsAt
                    : (DateTime?)null;
                announcements.Add(new SoftwareAnnouncementDescriptor
                {
                    AnnouncementId = value.announcement_id,
                    Title = LimitText(value.title.Trim(), 128),
                    Content = LimitText(value.content.Trim(), 4096),
                    Severity = value.severity,
                    PublishedAt = publishedAt,
                    EndsAt = parsedEndsAt
                });
            }
            return announcements.ToArray();
        }

        private static bool TryParseServerTime(
            string value,
            out DateTime result)
        {
            return DateTime.TryParse(
                value,
                null,
                System.Globalization.DateTimeStyles.AdjustToUniversal |
                System.Globalization.DateTimeStyles.AssumeUniversal,
                out result);
        }

        private static string LimitText(string value, int maximumLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maximumLength)
            {
                return value ?? string.Empty;
            }
            return value.Substring(0, maximumLength);
        }
    }
}
