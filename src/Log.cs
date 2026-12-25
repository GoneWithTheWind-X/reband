using System;
using System.IO;
using System.Text;

namespace Reband
{
    /// <summary>Small append-only text log in %LOCALAPPDATA%\Reband, rotated at 256 KB.</summary>
    static class Log
    {
        static readonly object gate = new object();

        public static string FilePath { get { return Path.Combine(AppInfo.DataDir, "reband.log"); } }

        public static void Write(string message)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(AppInfo.DataDir);
                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 256 * 1024)
                    {
                        string old = FilePath + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }
}
