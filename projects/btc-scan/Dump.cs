using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

class Dump
{
    static string key, secret, pass;

    static string Call(string method, string path, string query)
    {
        string ts = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        string qs = string.IsNullOrEmpty(query) ? "" : "?" + query;
        string msg = ts + method + path + qs;
        string sign;
        using (var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
            sign = Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(msg)));

        HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://www.okx.com" + path + qs);
        req.Method = method;
        req.Timeout = 10000;
        req.Headers["OK-ACCESS-KEY"] = key;
        req.Headers["OK-ACCESS-SIGN"] = sign;
        req.Headers["OK-ACCESS-TIMESTAMP"] = ts;
        req.Headers["OK-ACCESS-PASSPHRASE"] = pass;
        req.UserAgent = "Dump/1.0";
        try
        {
            using (var r = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }
        catch (WebException we)
        {
            if (we.Response != null)
                using (var sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                    return "ERR:" + sr.ReadToEnd();
            return "ERR:" + we.Message;
        }
    }

    static void Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
        string cfgPath = args.Length > 0 ? args[0] : "config.json";
        var ser = new JavaScriptSerializer();
        var cfg = (Dictionary<string, object>)ser.DeserializeObject(File.ReadAllText(cfgPath, Encoding.UTF8));
        key = Convert.ToString(cfg["Key"]);
        secret = Convert.ToString(cfg["Secret"]);
        pass = Convert.ToString(cfg["Passphrase"]);

        StringBuilder sb = new StringBuilder();
        sb.AppendLine("=== BALANCE ===");
        sb.AppendLine(Call("GET", "/api/v5/account/balance", ""));
        sb.AppendLine("=== FUNDING ===");
        sb.AppendLine(Call("GET", "/api/v5/asset/balances", ""));
        sb.AppendLine("=== POSITIONS ===");
        sb.AppendLine(Call("GET", "/api/v5/account/positions", ""));
        sb.AppendLine("=== FILLS ===");
        sb.AppendLine(Call("GET", "/api/v5/trade/fills", "instType=SWAP&limit=100"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(cfgPath), "dump.txt"), sb.ToString(), Encoding.UTF8);
    }
}