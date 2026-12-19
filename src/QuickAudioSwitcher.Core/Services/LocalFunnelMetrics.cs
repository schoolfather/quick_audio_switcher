using System;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Strictly local, zero-network funnel metrics (activation, D7 retention, Pro preview counter)
    /// storing only aggregate counts with no meeting titles, private app names, tokens, or calendar content.
    /// </summary>
    public static class LocalFunnelMetrics
    {
        public static void RecordDeviceSwitch(AppSettings settings)
        {
            if (settings == null) return;
            settings.LocalMetrics ??= new LocalFunnelMetricsData();
            settings.LocalMetrics.DeviceSwitchesCompleted++;
            MarkActivated(settings.LocalMetrics);
        }

        public static void RecordPreMeetingOpened(AppSettings settings)
        {
            if (settings == null) return;
            settings.LocalMetrics ??= new LocalFunnelMetricsData();
            settings.LocalMetrics.PreMeetingChecksOpened++;
        }

        public static void RecordPreMeetingCompleted(AppSettings settings)
        {
            if (settings == null) return;
            settings.LocalMetrics ??= new LocalFunnelMetricsData();
            settings.LocalMetrics.PreMeetingChecksCompleted++;
            MarkActivated(settings.LocalMetrics);
        }

        public static void RecordChatMixAdjusted(AppSettings settings)
        {
            if (settings == null) return;
            settings.LocalMetrics ??= new LocalFunnelMetricsData();
            settings.LocalMetrics.ChatMixAdjustments++;
            MarkActivated(settings.LocalMetrics);
        }

        public static void RecordProPreviewStarted(AppSettings settings)
        {
            if (settings == null) return;
            settings.LocalMetrics ??= new LocalFunnelMetricsData();
            settings.LocalMetrics.ProPreviewsStarted++;
        }

        private static void MarkActivated(LocalFunnelMetricsData m)
        {
            var now = DateTime.UtcNow;
            m.FirstActivatedUtc ??= now;
            m.LastActiveDayUtc = now.Date;
        }
    }
}
