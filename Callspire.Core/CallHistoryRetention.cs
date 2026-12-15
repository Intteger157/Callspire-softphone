using System;
using System.Collections.Generic;
using System.Linq;

namespace Softphone
{
    public static class CallHistoryRetention
    {
        public const int DefaultDays = 30;
        public static IReadOnlyList<int> Options { get; } = Array.AsReadOnly(new[] { 7, 14, 30, 60, 90, 180, 365 });

        public static int Normalize(int days) => Options.Contains(days) ? days : DefaultDays;

        public static DateTime GetStartDate(DateTime today, int days) => today.Date.AddDays(1 - Normalize(days));
    }
}
