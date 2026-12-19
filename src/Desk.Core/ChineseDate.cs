using System.Globalization;

namespace Desk.Core;

public static class ChineseDate
{
    public static DateTimeOffset Beijing(DateTimeOffset time) => time.ToOffset(TimeSpan.FromHours(8));
    public static string Label(DateTimeOffset time)
    {
        var date = Beijing(time).Date;
        var calendar = new ChineseLunisolarCalendar();
        var suffix = "";
        if (date >= calendar.MinSupportedDateTime && date <= calendar.MaxSupportedDateTime)
        {
            var year = calendar.GetYear(date); var month = calendar.GetMonth(date); var day = calendar.GetDayOfMonth(date);
            var leap = calendar.GetLeapMonth(year); var isLeap = month == leap;
            if (leap > 0 && month >= leap) month--;
            suffix = !isLeap ? (month, day) switch {
                (1, 1) => "春节", (1, 15) => "元宵节", (5, 5) => "端午节", (7, 7) => "七夕",
                (8, 15) => "中秋节", (9, 9) => "重阳节", (12, 8) => "腊八节", _ => "" } : "";
            if (date < calendar.MaxSupportedDateTime.Date && calendar.GetMonth(date.AddDays(1)) == 1 && calendar.GetDayOfMonth(date.AddDays(1)) == 1) suffix = "除夕";
            if (suffix.Length == 0)
            {
                string[] months = ["正", "二", "三", "四", "五", "六", "七", "八", "九", "十", "冬", "腊"];
                string[] digits = ["一", "二", "三", "四", "五", "六", "七", "八", "九", "十"];
                var dayText = day switch { 10 => "初十", 20 => "二十", 30 => "三十", < 10 => "初" + digits[day - 1], < 20 => "十" + digits[day - 11], _ => "廿" + digits[day - 21] };
                suffix = (isLeap ? "闰" : "") + months[month - 1] + "月" + dayText;
            }
        }
        var solar = (date.Month, date.Day) switch { (1, 1) => "元旦", (5, 1) => "劳动节", (10, 1) => "国庆节", _ => "" };
        if (solar.Length > 0) suffix = solar;
        return $"{date:yyyy年M月d日} 周{"日一二三四五六"[(int)date.DayOfWeek]} {suffix}".Trim();
    }
}
