using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace PcRecorder
{
    /// <summary>
    /// Updates from GitHub Releases. The new exe is checked against the SHA-256 GitHub publishes and
    /// swapped in beside the running one, so it is used from the next start.
    /// </summary>
    static class Updater
    {
        /// <summary>"owner/name" of the GitHub repository. Updates are off while this is empty.</summary>
        public static readonly string Repo = "yuchike/PcAudioRecorder";
        const string Asset = "PcAudioRecorder.exe";

        public static Version Current
        {
            get { var v = typeof(Updater).Assembly.GetName().Version; return new Version(v.Major, v.Minor, v.Build); }
        }

        /// <summary>Removes the previous version left by the last update.</summary>
        public static void CleanUp(string exe)
        {
            try { File.Delete(exe + ".old"); File.Delete(exe + ".new"); } catch { }
        }

        /// <summary>Installs a newer release if there is one. Returns its version, or null.</summary>
        public static Version Run(string exe)
        {
            if (Repo == "") return null;
            return Run("https://api.github.com/repos/" + Repo + "/releases/latest", "https://github.com/" + Repo + "/releases/download/", exe, Current);
        }

        public static Version Run(string feed, string allowedPrefix, string exe, Version current)
        {
            // .NET Framework may still default to old TLS versions
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            string url, sha; Version latest;
            if (!Parse(Encoding.UTF8.GetString(Get(feed, 5000000)), Asset, out latest, out url, out sha) || latest <= current) return null;
            if (!url.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新ファイルの場所が正しくありません");

            byte[] data = Get(url, 100000000);
            string actual;
            using (var h = SHA256.Create()) actual = BitConverter.ToString(h.ComputeHash(data)).Replace("-", "");
            if (!actual.Equals(sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新ファイルが壊れています");

            File.WriteAllBytes(exe + ".new", data);
            File.Delete(exe + ".old");
            File.Move(exe, exe + ".old"); // Windows allows renaming a running exe
            try { File.Move(exe + ".new", exe); }
            catch { File.Move(exe + ".old", exe); throw; }
            return latest;
        }

        /// <summary>Reads a GitHub release. False if it has no usable exe with a checksum.</summary>
        public static bool Parse(string json, string asset, out Version version, out string url, out string sha)
        {
            version = null; url = sha = null;
            var r = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
            object tag, assets;
            if (r == null || !r.TryGetValue("tag_name", out tag) || !r.TryGetValue("assets", out assets)) return false;
            if (!Version.TryParse(((string)tag).TrimStart('v', 'V'), out version) || version.Build < 0) return false;
            foreach (Dictionary<string, object> a in (object[])assets)
            {
                object digest;
                if ((string)a["name"] != asset || !a.TryGetValue("digest", out digest)) continue;
                string d = digest as string;
                if (d == null || !d.StartsWith("sha256:")) continue;
                url = (string)a["browser_download_url"]; sha = d.Substring(7);
                return true;
            }
            return false;
        }

        static byte[] Get(string url, int limit)
        {
            var q = (HttpWebRequest)WebRequest.Create(url);
            q.UserAgent = "PcAudioRecorder"; q.Timeout = 15000; q.ReadWriteTimeout = 30000;
            using (var r = q.GetResponse()) using (var s = r.GetResponseStream())
            {
                var m = new MemoryStream(); var b = new byte[65536]; int n;
                while ((n = s.Read(b, 0, b.Length)) > 0)
                {
                    m.Write(b, 0, n);
                    if (m.Length > limit) throw new InvalidDataException("更新ファイルが大きすぎます");
                }
                return m.ToArray();
            }
        }
    }
}
