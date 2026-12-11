/*
    Diagnostics log for QTTabBar.

    The exception log only records failures, which makes "it still runs the old
    code" impossible to prove from the user's machine. This log always records a
    small startup banner (assembly path, file build stamp, OS/CLR) plus the
    lifecycle of the parts that keep breaking: plugin scanning and the options
    dialog. It is capped and never throws, so it can stay enabled in release
    builds.
*/

using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace QTTabBarLib {
    internal static class DiagLog {
        private const long MAX_BYTES = 1024 * 1024;

        private static readonly object gate = new object();
        private static string logPath;
        private static bool failed;

        private static string LogPath {
            get {
                if(logPath != null) return logPath;
                try {
                    string dir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QTTabBar");
                    if(!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    logPath = Path.Combine(dir, "QTTabBarDiag.log");
                }
                catch {
                    failed = true;
                }
                return logPath;
            }
        }

        internal static void Write(string topic, string message) {
            if(failed) return;
            try {
                string path = LogPath;
                if(path == null) return;
                lock(gate) {
                    try {
                        FileInfo fi = new FileInfo(path);
                        if(fi.Exists && fi.Length > MAX_BYTES) {
                            File.Copy(path, path + ".old", true);
                            File.Delete(path);
                        }
                    }
                    catch {
                    }
                    File.AppendAllText(path,
                            string.Format("{0:yyyy-MM-dd HH:mm:ss.fff}\t{1}\t{2}\r\n",
                                    DateTime.Now, topic, message), Encoding.UTF8);
                }
            }
            catch {
                failed = true;
            }
        }

        // Which build is really running: the shell extension is installed into the GAC,
        // and a same-version install leaves the old copy there, so the path and the
        // linker stamp are the only trustworthy identifiers.
        internal static void Banner() {
            try {
                Assembly asm = Assembly.GetExecutingAssembly();
                string location = asm.Location;
                string stamp;
                try {
                    stamp = QTUtility.GetLinkerTimestamp().ToString("yyyy-MM-dd HH:mm:ss");
                }
                catch {
                    stamp = "?";
                }
                string fileTime = "?";
                try {
                    fileTime = File.GetLastWriteTime(location).ToString("yyyy-MM-dd HH:mm:ss");
                }
                catch {
                }
                Write("banner", string.Format(
                        "pid={0} proc={1} asm={2} ver={3} buildstamp={4} filetime={5} clr={6} os={7}",
                        System.Diagnostics.Process.GetCurrentProcess().Id,
                        System.Diagnostics.Process.GetCurrentProcess().ProcessName,
                        location, asm.GetName().Version, stamp, fileTime,
                        Environment.Version, Environment.OSVersion));

                // The GAC copy on disk can be newer than the code this process loaded:
                // installing over a running Explorer replaces the file but not the running
                // image, and every symptom then looks like "the fix did nothing". Say so
                // explicitly instead of leaving the user to guess.
                try {
                    DateTime dllTime = File.GetLastWriteTime(location);
                    DateTime started = System.Diagnostics.Process.GetCurrentProcess().StartTime;
                    if(dllTime > started.AddSeconds(5)) {
                        Write("banner", "STALE: dll on disk (" + dllTime.ToString("HH:mm:ss")
                                + ") is newer than this explorer process (" + started.ToString("HH:mm:ss")
                                + ") - restart Explorer (Task Manager > Windows Explorer > Restart) to load it");
                    }
                }
                catch {
                }
            }
            catch(Exception ex) {
                Write("banner", "failed: " + ex.Message);
            }
        }
    }
}