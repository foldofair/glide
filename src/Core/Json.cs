using System;
using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Glide.Core
{
    /// <summary>Small helpers over the JSON support that ships with Windows' .NET Framework.</summary>
    public static class Json
    {
        private static JavaScriptSerializer Create()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        }

        public static string Write(object value) { return Create().Serialize(value); }

        public static IDictionary<string, object> ReadObject(string text)
        {
            object o;
            try { o = Create().DeserializeObject(text); }
            catch (Exception) { throw new ProtocolException("The reply was not valid JSON."); }
            var d = o as IDictionary<string, object>;
            if (d == null) throw new ProtocolException("The reply was not a JSON object.");
            return d;
        }

        public static Dictionary<string, object> Obj(params object[] pairs)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) d[(string)pairs[i]] = pairs[i + 1];
            return d;
        }

        public static object Get(IDictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(IDictionary<string, object> d, string key) { return Get(d, key) as string; }
        public static IDictionary<string, object> Child(IDictionary<string, object> d, string key) { return Get(d, key) as IDictionary<string, object>; }

        public static IEnumerable<IDictionary<string, object>> Objects(IDictionary<string, object> d, string key)
        {
            var list = Get(d, key) as IEnumerable;
            if (list == null || list is string) yield break;
            foreach (object o in list)
            {
                var item = o as IDictionary<string, object>;
                if (item != null) yield return item;
            }
        }

        private static double? ToNumber(object v)
        {
            double n;
            if (v is int) n = (int)v;
            else if (v is long) n = (long)v;
            else if (v is decimal) n = (double)(decimal)v;
            else if (v is double) n = (double)v;
            else return null;
            if (double.IsNaN(n) || double.IsInfinity(n) || Math.Abs(n) > 1000000000) return null;
            return n;
        }

        public static double? Number(IDictionary<string, object> d, string key) { return ToNumber(Get(d, key)); }

        public static int? Int(IDictionary<string, object> d, string key)
        {
            double? n = Number(d, key);
            return n == null ? (int?)null : (int)Math.Round(n.Value);
        }

        /// <summary>A list made up only of numbers, or null.</summary>
        public static int[] Ints(IDictionary<string, object> d, string key)
        {
            var list = Get(d, key) as IEnumerable;
            if (list == null || list is string || list is IDictionary) return null;
            var result = new List<int>();
            foreach (object o in list)
            {
                double? n = ToNumber(o);
                if (n == null) return null;
                result.Add((int)Math.Round(n.Value));
            }
            return result.ToArray();
        }

        public static int IntOr(IDictionary<string, object> d, string key, int fallback)
        {
            int? v = Int(d, key);
            return v == null ? fallback : v.Value;
        }

        /// <summary>A moment given in seconds since 1970, in local time.</summary>
        public static DateTime? Time(IDictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            if (!(v is int || v is long)) return null;
            long seconds = Convert.ToInt64(v);
            if (seconds <= 0 || seconds > 253402300799) return null; // Past the year 9999.
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds).ToLocalTime();
        }

        public static bool BoolOr(IDictionary<string, object> d, string key, bool fallback)
        {
            object v = Get(d, key);
            return v is bool ? (bool)v : fallback;
        }
    }
}
