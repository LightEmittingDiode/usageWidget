using System;

namespace CodexUsageWidget
{
    internal static class PayrollTests
    {
        static void Check(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            Console.WriteLine("PASS " + name);
        }

        public static void Main()
        {
            var defaults = new SalaryProfile();
            Check(defaults.Period==2 && defaults.Amount==4294000m && !defaults.Enabled && !defaults.Net, "new salary defaults");
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            var saved = serializer.Deserialize<SalaryProfile>("{\"Period\":3,\"Amount\":12000000,\"Enabled\":true}");
            Check(saved.Period==3 && saved.Amount==12000000m && saved.Enabled, "saved salary unchanged");
            decimal rate;
            foreach (string value in new[] { "", "12.345", "-1", "100.01", "1,2", "NaN", "2e3" })
                Check(!SalaryProfile.TryRate(value, out rate), "reject " + value);
            foreach (string value in new[] { "0", "0.01", "12.50", "100" })
                Check(SalaryProfile.TryRate(value, out rate), "accept " + value);

            Check(SalaryProfile.NormalizeRate("１２．５０")=="12.50","full-width displayed as ASCII");
            Check(SalaryProfile.TryRate("１２．５０",out rate) && rate==12.5m,"full-width rate");
            Check(!SalaryProfile.TryRate("１００．０１",out rate),"full-width out of bounds");
            Check(!SalaryProfile.TryRate("１２．３４５",out rate),"full-width precision");
            var p = new SalaryProfile { Net = true };
            p.RestoreRate();
            Check(p.AfterTax(3000000m) == 3000000m, "default zero");
            p.TaxRate = 100m;
            Check(p.AfterTax(3000000m) == 0m, "full deduction");
            p.TaxRate = 12.5m;
            Check(p.AfterTax(3000000m) == 2625000m, "flat rate");
            DateTime start = new DateTime(2027,12,31,23,59,40);
            p.Append(start,31536000m);
            p.Append(start.AddSeconds(5),31536000m);
            Check(p.History.Count == 1, "unchanged");
            p.TaxRate = 10m;
            p.Append(start.AddSeconds(10),31536000m);
            p.Append(start.AddSeconds(20),31622400m);
            // Every second counts as work here, as in the old calendar-time accrual.
            Func<DateTime, DateTime, double> always = (a, b) => b > a ? (b - a).TotalSeconds : 0;
            Check(p.Accrued(start,start.AddSeconds(30),always) == 26.75m, "rate change and leap year");
            p.Net = false;
            Check(p.Accrued(start,start.AddSeconds(30),always) == 30m, "gross history");

            // Only 09:00-10:00 is work time: pay accrues in that hour and nowhere else.
            Func<DateTime, DateTime, double> nineToTen = (a, b) => {
                double s = 0;
                for (DateTime d = a.Date; d < b; d = d.AddDays(1)) {
                    DateTime x = d.AddHours(9) > a ? d.AddHours(9) : a, y = d.AddHours(10) < b ? d.AddHours(10) : b;
                    if (y > x) s += (y - x).TotalSeconds;
                }
                return s;
            };
            var hourly = new SalaryProfile();
            DateTime day = new DateTime(2027,3,1);
            hourly.Append(day, 365m);   // 365 work hours in 2027 -> 1 per hour worked
            Check(hourly.Accrued(day.AddHours(8),day.AddHours(9.5),nineToTen) == 0.5m, "accrues only in work time");
            Check(hourly.Accrued(day.AddHours(10),day.AddHours(23),nineToTen) == 0m, "nothing after work");
            var old = new SalaryProfile();
            old.History.Add(new PaySlice { Start=start.Ticks, Gross=36000000m, Net=31520400m });
            old.RestoreRate();
            Check(old.TaxRate == 12.44m && old.History[0].Net == 31520400m, "legacy rate and history");
            old.TaxRate=0m;
            old.RestoreRate();
            Check(old.TaxRate==0m, "manual zero persists");
        }
    }
}
