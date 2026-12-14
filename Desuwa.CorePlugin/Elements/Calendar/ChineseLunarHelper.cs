using System.Globalization;

namespace Desuwa.CorePlugin.Elements.Calendar;

internal readonly record struct LunarDayInfo(
    string Label,
    string MonthLabel,
    string YearGanZhi,
    bool IsHighlight);

internal static class ChineseLunarHelper {
    static readonly ChineseLunisolarCalendar Lunar = new();

    static readonly string[] LunarMonthNames = [
        "正", "二", "三", "四", "五", "六", "七", "八", "九", "十", "冬", "腊"
    ];

    static readonly string[] LunarDayNames = [
        "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
        "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
        "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十"
    ];

    static readonly string[] HeavenlyStems = ["甲", "乙", "丙", "丁", "戊", "己", "庚", "辛", "壬", "癸"];
    static readonly string[] EarthlyBranches = ["子", "丑", "寅", "卯", "辰", "巳", "午", "未", "申", "酉", "戌", "亥"];

    // Index k = floor(eclipticLongitude / 15) for 0..23 starting from Chunfen (0 deg).
    static readonly string[] SolarTermNames = [
        "春分", "清明", "谷雨", "立夏", "小满", "芒种",
        "夏至", "小暑", "大暑", "立秋", "处暑", "白露",
        "秋分", "寒露", "霜降", "立冬", "小雪", "大雪",
        "冬至", "小寒", "大寒", "立春", "雨水", "惊蛰"
    ];

    internal static LunarDayInfo GetInfo(DateOnly date) {
        var dt = date.ToDateTime(TimeOnly.MinValue);
        if (dt < Lunar.MinSupportedDateTime || dt > Lunar.MaxSupportedDateTime)
            return new LunarDayInfo(string.Empty, string.Empty, string.Empty, false);

        int lunarYear = Lunar.GetYear(dt);
        int rawMonth = Lunar.GetMonth(dt);
        int lunarDay = Lunar.GetDayOfMonth(dt);
        int leapMonth = Lunar.GetLeapMonth(lunarYear);

        bool isLeap = leapMonth > 0 && rawMonth == leapMonth;
        int actualMonth = leapMonth > 0 && rawMonth >= leapMonth ? rawMonth - 1 : rawMonth;

        string monthName = (isLeap ? "闰" : string.Empty) + LunarMonthNames[actualMonth - 1] + "月";
        string yearGanZhi = GetGanZhiYear(lunarYear);

        if (GetTraditionalFestival(dt, isLeap, actualMonth, lunarDay) is { } festival)
            return new LunarDayInfo(festival, monthName, yearGanZhi, true);

        if (GetSolarTerm(date) is { } solarTerm)
            return new LunarDayInfo(solarTerm, monthName, yearGanZhi, true);

        string dayLabel = lunarDay == 1 ? monthName : LunarDayNames[lunarDay - 1];
        return new LunarDayInfo(dayLabel, monthName, yearGanZhi, false);
    }

    static string GetGanZhiYear(int lunarYear) {
        int offset = lunarYear - 4;
        int stem = ((offset % 10) + 10) % 10;
        int branch = ((offset % 12) + 12) % 12;
        return HeavenlyStems[stem] + EarthlyBranches[branch] + "年";
    }

    static string? GetTraditionalFestival(DateTime dt, bool isLeap, int month, int day) {
        if (!isLeap) {
            if (month == 12 && dt.AddDays(1) <= Lunar.MaxSupportedDateTime) {
                var next = dt.AddDays(1);
                if (Lunar.GetMonth(next) == 1 && Lunar.GetDayOfMonth(next) == 1)
                    return "除夕";
            }

            return (month, day) switch {
                (1, 1) => "春节",
                (1, 15) => "元宵",
                (2, 2) => "龙抬头",
                (5, 5) => "端午",
                (7, 7) => "七夕",
                (7, 15) => "中元",
                (8, 15) => "中秋",
                (9, 9) => "重阳",
                (12, 8) => "腊八",
                (12, 23) => "小年",
                _ => null
            };
        }
        return null;
    }

    internal static string? GetSolarTerm(DateOnly date) {
        // Evaluate apparent solar ecliptic longitude at start and end of the CST (UTC+8) day.
        double jdStart = ToJulianDayUtc(date.Year, date.Month, date.Day, 0) - 8.0 / 24.0;
        double jdEnd = jdStart + 1.0;

        int segStart = (int)Math.Floor(SolarApparentLongitude(jdStart) / 15.0);
        int segEnd = (int)Math.Floor(SolarApparentLongitude(jdEnd) / 15.0);

        if (segStart == segEnd)
            return null;

        int termIndex = ((segEnd % 24) + 24) % 24;
        return SolarTermNames[termIndex];
    }

    static double ToJulianDayUtc(int year, int month, int day, double hourUtc) {
        if (month <= 2) {
            year -= 1;
            month += 12;
        }
        int a = year / 100;
        int b = 2 - a + a / 4;
        return Math.Floor(365.25 * (year + 4716))
             + Math.Floor(30.6001 * (month + 1))
             + day + hourUtc / 24.0 + b - 1524.5;
    }

    // Meeus Chapter 25 solar apparent ecliptic longitude in degrees [0, 360).
    static double SolarApparentLongitude(double jd) {
        double t = (jd - 2451545.0) / 36525.0;
        double l0 = 280.46646 + 36000.76983 * t + 0.0003032 * t * t;
        double mDeg = 357.52911 + 35999.05029 * t - 0.0001537 * t * t;
        double m = mDeg * (Math.PI / 180.0);

        double c = (1.914602 - 0.004817 * t - 0.000014 * t * t) * Math.Sin(m)
                 + (0.019993 - 0.000101 * t) * Math.Sin(2.0 * m)
                 + 0.000289 * Math.Sin(3.0 * m);

        double sunTrueLon = l0 + c;
        double omega = (125.04 - 1934.136 * t) * (Math.PI / 180.0);
        double lambda = sunTrueLon - 0.00569 - 0.00478 * Math.Sin(omega);

        double normalized = lambda % 360.0;
        return normalized < 0 ? normalized + 360.0 : normalized;
    }
}
