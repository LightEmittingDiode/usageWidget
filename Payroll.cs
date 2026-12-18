using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace CodexUsageWidget
{
    internal sealed class Contributions
    {
        public int Family = 1, Children = 0, Percent = 100;
        public decimal Exempt = 0;
        // Pension, health, long-term care, employment, industrial accident.
        public bool[] Covered = { true, true, true, true, true };
        public decimal[] Relief = new decimal[5];
        public decimal? PensionBase = null, MedicalBase = null, EmploymentBase = null;

        public void Validate()
        {
            if (Family < 1 || Children < 0 || Children >= Family ||
                (Percent != 80 && Percent != 100 && Percent != 120) ||
                Exempt < 0 || PensionBase < 0 || MedicalBase < 0 || EmploymentBase < 0 ||
                Covered.Length != 5 || Relief.Length != 5 || Array.Exists(Relief, x => x < 0 || x > 100))
                throw new ArgumentException("Check family size, children, pay bases and relief.");
        }
        public decimal Premium(int i, decimal charge)
        {
            if (!Covered[i]) return 0;
            return Payroll.Tens(charge * (100 - Relief[i]) / 100m);
        }
    }

    internal sealed class PayQuote
    {
        internal decimal Annual, PensionRate, Pension, Medical, Care, Employment, Tax, Local;
        internal bool Provisional;
        // Populated only for the Calculate dialog. No trace is written to disk.
        internal string[] Details;
        internal decimal[] ChargeBases, ChargeRates;
        internal static string Money(decimal value) { return "₩"+value.ToString("N0", CultureInfo.InvariantCulture); }
        internal static string Percent(decimal value) { return (value*100m).ToString("0.######", CultureInfo.InvariantCulture)+"%"; }
        internal static string PremiumNote(Contributions c,int index,string formula,decimal beforeRelief,bool korean)
        {
            if(!c.Covered[index]) return korean ? "미가입" : "Not enrolled";
            if(c.Relief[index]>0)
                formula+=" · "+Money(beforeRelief)+(korean ? "에서 "+Percent(c.Relief[index]/100m)+" 감면" : " before "+Percent(c.Relief[index]/100m)+" relief");
            return formula;
        }
        internal decimal Total { get { return Pension + Medical + Care + Employment + Tax + Local; } }
        internal decimal Deduction { get { return Annual == 0 ? 0 : Total * 12 / Annual; } }
        internal decimal TakeHome { get { return 1m - Deduction; } }
        internal decimal NetYear { get { return Annual - Total * 12; } }
    }

    internal sealed class Payroll
    {
        public class Effective { public int from {get;set;} public int through {get;set;} }
        public class Bounds : Effective { public decimal min {get;set;} public decimal max {get;set;}
            public decimal Apply(decimal v) { return Math.Max(min, Math.Min(max,v)); } }
        public class Rates : Effective {
            public decimal medical {get;set;} public decimal care {get;set;} public decimal employment {get;set;}
        }
        public class TaxRule : Effective {
            public string table {get;set;} public string above {get;set;}
            public decimal[] child {get;set;} public decimal minimum {get;set;} public decimal local {get;set;}
        }
        public class Rules {
            public string version {get;set;}
            public int pensionBaseYear {get;set;}
            public decimal pensionBase {get;set;} public decimal pensionStep {get;set;} public decimal pensionCap {get;set;}
            public Bounds[] limits {get;set;} public Bounds[] health {get;set;}
            public Rates[] rates {get;set;} public TaxRule[] tax {get;set;}
        }

        private readonly Rules rules;
        private readonly Dictionary<string,decimal[][]> data = new Dictionary<string,decimal[][]>();
        private readonly SortedSet<DateTime> dates = new SortedSet<DateTime>();
        internal static readonly string Folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"payroll");
        internal static long Stamp()
        {
            long n = 0;
            foreach (string f in Directory.GetFiles(Folder))
                n = unchecked(n * 397 + File.GetLastWriteTimeUtc(f).Ticks + new FileInfo(f).Length);
            return n;
        }
        internal Payroll()
        {
            rules = new JavaScriptSerializer().Deserialize<Rules>(File.ReadAllText(Path.Combine(Folder,"rules.json")));
            foreach (Effective[] group in new Effective[][] { rules.limits, rules.health, rules.rates, rules.tax })
            {
                int last = 0;
                foreach (Effective item in group) {
                    if (item.from <= last) throw new InvalidDataException("Unsorted payroll rules");
                    last = item.from;
                    dates.Add(DateTime.ParseExact(last.ToString(),"yyyyMMdd",CultureInfo.InvariantCulture));
                }
            }
            foreach (TaxRule r in rules.tax) {
                decimal[][] rows = Load(r.table,13), high = Load(r.above,4);
                for(int i=0;i<rows.Length;i++) {
                    if (rows[i][0]>rows[i][1] || (i>0 && rows[i-1][1]!=rows[i][0]))
                        throw new InvalidDataException("Tax table gap");
                }
                decimal[] end = rows[rows.Length-1];
                if (end[0]!=end[1] || high[0][0]!=end[0] || r.child.Length!=3)
                    throw new InvalidDataException("Tax table boundary");
            }
        }
        private decimal[][] Load(string file,int width)
        {
            if (data.ContainsKey(file)) return data[file];
            if (Path.GetFileName(file)!=file) throw new InvalidDataException();
            string[] lines=File.ReadAllLines(Path.Combine(Folder,file));
            var rows = new List<decimal[]>();
            for (int i=1;i<lines.Length;i++) {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                var r=Array.ConvertAll(lines[i].Split(','),x=>decimal.Parse(x,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture));
                if(r.Length!=width) throw new InvalidDataException(file);
                rows.Add(r);
            }
            return data[file]=rows.ToArray();
        }
        private static T At<T>(T[] list,int day) where T:Effective
        {
            for(int i=list.Length-1;i>=0;i--) if(list[i].from<=day) return list[i];
            throw new InvalidDataException("No payroll rule for this date.");
        }
        internal DateTime Next(DateTime at)
        {
            DateTime next=new DateTime(at.Year+1,1,1);
            foreach(DateTime date in dates) if(date>at && date<next) return date;
            return next;
        }
        internal static decimal Tens(decimal n) { return decimal.Truncate(n/10m)*10m; }
        internal decimal PensionRate(int year)
        {
            return Math.Min(rules.pensionCap, rules.pensionBase + rules.pensionStep * Math.Max(0, year-rules.pensionBaseYear));
        }
        private decimal Withholding(TaxRule rule,decimal wage,Contributions c,string[] log,bool korean)
        {
            decimal[][] rows=data[rule.table];
            if(wage<rows[0][0]) {
                if(log!=null) log[4]=korean ? "과세 급여 "+PayQuote.Money(wage)+" · 최저 구간 "+PayQuote.Money(rows[0][0])+" 미만" : "Taxable pay "+PayQuote.Money(wage)+" is below "+PayQuote.Money(rows[0][0])+".";
                return 0;
            }
            int lo=0, hi=rows.Length;
            while(lo+1<hi){
                int mid=(lo+hi)/2;
                if(rows[mid][0]<=wage) lo=mid; else hi=mid;
            }
            decimal[] row=rows[lo];
            decimal amount=row[1+Math.Min(11,c.Family)];
            if(c.Family>11) amount-=(row[11]-row[12])*(c.Family-11);
            if(log!=null) {
                log[4]=(korean ? "공제 대상 "+c.Family+"명 · 간이세액표 " : "Family "+c.Family+" · Table ")+PayQuote.Money(row[0])+
                    (row[0]==row[1] ? "" : "–"+PayQuote.Money(row[1]-1))+" → "+PayQuote.Money(amount);
            }
            decimal[][] upper=data[rule.above];
            for(int i=upper.Length-1;i>=0;i--){
                decimal[] b=upper[i];
                if(wage<=b[0]) continue;
                if(log!=null) log[4]+=" + "+PayQuote.Money(b[1])+" + "+PayQuote.Money(wage-b[0])+
                    " × "+PayQuote.Percent(b[2])+" × "+PayQuote.Percent(b[3]);
                amount+=b[1]+(wage-b[0])*b[2]*b[3];
                break;
            }
            if(c.Children>0) {
                decimal credit=c.Children==1 ? rule.child[0] : rule.child[1]+(c.Children-2)*rule.child[2];
                amount-=credit;
                if(log!=null) log[4]+=" − "+PayQuote.Money(credit)+(korean ? " 자녀 공제" : " child credit");
            }
            if(log!=null) log[4]+=(korean ? " · 원천징수 " : " · Withholding ")+c.Percent+"%";
            amount=Tens(Math.Max(0m,amount)*c.Percent/100m);
            if(log!=null && amount<rule.minimum) log[4]+=korean ? " · 소액부징수 기준 "+PayQuote.Money(rule.minimum)+" 미만" : " · Below "+PayQuote.Money(rule.minimum)+" minimum";
            return amount<rule.minimum ? 0 : amount;
        }
        internal PayQuote Quote(DateTime at, decimal annual, Contributions c,bool trace=false,bool korean=false)
        {
            if(annual<0) throw new ArgumentOutOfRangeException("annual");
            c.Validate();
            int day=at.Year*10000+at.Month*100+at.Day;
            Bounds limits=At(rules.limits,day), health=At(rules.health,day);
            Rates r=At(rules.rates,day);
            TaxRule tax=At(rules.tax,day);
            var q=new PayQuote { Annual=annual, PensionRate=PensionRate(at.Year),
                Provisional=day>limits.through || day>health.through || day>r.through };
            if(trace) {
                q.Details=new string[7];
                q.ChargeRates=new decimal[] {q.PensionRate,r.medical/2,r.care/r.medical,r.employment,0,0,tax.local};
                q.ChargeBases=new decimal[7];
            }
            if(annual==0) {
                if(trace) for(int i=0;i<7;i++) q.Details[i]=korean ? "세전 급여 없음" : "No gross pay";
                return q;
            }
            decimal taxable=Math.Max(0,decimal.Floor(annual/12)-c.Exempt);
            decimal basis=limits.Apply(decimal.Floor((c.PensionBase??taxable)/1000)*1000);
            decimal pension=Tens(basis*q.PensionRate);
            decimal medicalBase=c.MedicalBase??taxable;
            decimal rawMedical=medicalBase*r.medical/2;
            decimal medical=Tens(health.Apply(rawMedical));
            decimal employmentBase=c.EmploymentBase??taxable;
            decimal employment=Tens(employmentBase*r.employment);
            q.Pension=c.Premium(0,pension);
            q.Medical=c.Premium(1,medical);
            decimal care=Tens(q.Medical*r.care/r.medical);
            q.Care=c.Premium(2,care);
            q.Employment=c.Premium(3,employment);
            q.Tax=Withholding(tax,taxable,c,q.Details,korean);
            q.Local=Tens(q.Tax*tax.local);
            if(trace) {
                q.ChargeBases=new decimal[] {basis,medicalBase,q.Medical,employmentBase,0,taxable,q.Tax};
                // Withholding uses the table. Show its effective share only after calculation.
                q.ChargeRates[5]=taxable>0 ? q.Tax/taxable : 0;
                q.Details[0]=PayQuote.PremiumNote(c,0,PayQuote.Money(basis)+" × "+PayQuote.Percent(q.PensionRate)+
                    (basis!=(c.PensionBase??taxable) ? (korean ? " · 기준액 조정" : " · Adjusted base") : ""),pension,korean);
                q.Details[1]=PayQuote.PremiumNote(c,1,PayQuote.Money(medicalBase)+" × "+PayQuote.Percent(r.medical/2)+
                    (rawMedical<health.min ? (korean ? " · 하한 적용" : " · Minimum") : rawMedical>health.max ? (korean ? " · 상한 적용" : " · Maximum") : ""),medical,korean);
                q.Details[2]=PayQuote.PremiumNote(c,2,PayQuote.Money(q.Medical)+" × "+PayQuote.Percent(r.care)+" / "+PayQuote.Percent(r.medical),care,korean);
                q.Details[3]=PayQuote.PremiumNote(c,3,PayQuote.Money(employmentBase)+" × "+PayQuote.Percent(r.employment),employment,korean);
                q.Details[5]=PayQuote.Money(q.Tax)+" × "+PayQuote.Percent(tax.local);
                q.Details[6]=(korean ? "세전 급여 " : "Gross ")+PayQuote.Money(decimal.Floor(annual/12))+(korean ? " − 비과세 " : " − exempt ")+PayQuote.Money(c.Exempt)+" → "+PayQuote.Money(taxable);
            }
            return q;
        }
    }

    // Keep the gross and net rates independently so changing the view never changes history.
    internal sealed class PaySlice
    {
        public long Start {get;set;}
        public decimal Gross {get;set;}
        public decimal Net {get;set;}
    }
    internal sealed class SalaryProfile
    {
        public bool Enabled = false, Net = false;
        public int Period = 2, Since = 1;
        public long Custom = DateTime.Today.Ticks;
        public decimal Amount = 4294000m;
        // A missing field identifies profiles saved before manual rates.
        public decimal? TaxRate;
        public Contributions Options = new Contributions();
        public bool AutoRate = true;
        public List<PaySlice> History = new List<PaySlice>();
        public static decimal Seconds(int year) { return DateTime.IsLeapYear(year) ? 31622400m : 31536000m; }
        internal void RestoreRate()
        {
            if (TaxRate.HasValue) return;
            TaxRate = 0m;
            if (History.Count == 0) return;
            PaySlice last = History[History.Count - 1];
            if (last.Gross > 0 && last.Net >= 0 && last.Net <= last.Gross)
                TaxRate = Math.Round((last.Gross - last.Net) * 100m / last.Gross, 2, MidpointRounding.AwayFromZero);
        }

        internal static string NormalizeRate(string text)
        {
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] >= '\uFF10' && chars[i] <= '\uFF19')
                    chars[i] = (char)('0' + chars[i] - '\uFF10');
                else if (chars[i] == '\uFF0E') chars[i] = '.';
            }
            return new string(chars);
        }

        internal static bool TryRate(string text, out decimal rate)
        {
            rate = 0m;
            text = NormalizeRate(text).Trim();
            int dot = text.IndexOf('.');
            if (dot >= 0 && text.Length - dot > 3) return false;
            return decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out rate)
                && rate >= 0m && rate <= 100m;
        }

        internal decimal AfterTax(decimal gross)
        {
            return gross * (100m - TaxRate.GetValueOrDefault()) / 100m;
        }

        internal void Append(DateTime at, decimal annual)
        {
            decimal net = AfterTax(annual);
            if (History.Count > 0)
            {
                PaySlice last = History[History.Count - 1];
                if (at.Ticks < last.Start) return;
                if (last.Gross == annual && last.Net == net && new DateTime(last.Start).Year == at.Year) return;
                if (last.Start == at.Ticks) History.RemoveAt(History.Count - 1);
            }
            History.Add(new PaySlice { Start = at.Ticks, Gross = annual, Net = net });
        }

        // Pay accrues only during scheduled work time (work days, shift hours, lunch
        // excluded), like the yellow work line. A slice's annual amount is spread over
        // that year's scheduled work seconds, so an hourly rate accrues exactly per hour worked.
        internal decimal Accrued(DateTime start, DateTime now, Func<DateTime, DateTime, double> workSeconds)
        {
            decimal total=0;
            for(int i=History.Count-1;i>=0;i--){
                var h=History[i];
                long end=i+1<History.Count ? Math.Min(now.Ticks,History[i+1].Start) : now.Ticks;
                if(end<=start.Ticks) break;
                DateTime from=new DateTime(Math.Max(h.Start,start.Ticks)), to=new DateTime(end);
                decimal annual=Net?h.Net:h.Gross;
                // Split at New Year: each part uses its own year's scheduled seconds.
                while(from<to){
                    DateTime yearStart=new DateTime(from.Year,1,1), nextYear=yearStart.AddYears(1);
                    DateTime partEnd=to<nextYear ? to : nextYear;
                    double yearSeconds=workSeconds(yearStart,nextYear);
                    if(yearSeconds>0) total+=annual*(decimal)workSeconds(from,partEnd)/(decimal)yearSeconds;
                    from=partEnd;
                }
            }
            return total;
        }
    }
}
