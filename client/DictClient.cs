using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Management;
using System.Threading;
using System.Windows.Forms;

namespace DictDesktop
{
    internal static class Program
    {
        private const uint CREATE_SUSPENDED = 0x00000004;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
        private const int SW_RESTORE = 9;

        private static IntPtr jobHandle = IntPtr.Zero;
        private static string logPath = "";
        private static string sessionPath = "";
        private static int sessionBrowserPid = 0;

        [STAThread]
        private static int Main(string[] args)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string dataDir = Path.Combine(baseDir, "data");
            Directory.CreateDirectory(Path.Combine(dataDir, "logs"));
            logPath = Path.Combine(dataDir, "logs", "client.log");
            sessionPath = Path.Combine(dataDir, "client-session.txt");

            string mutexName = "Local\\DictDesktopClient_" + ShortHash(baseDir.ToLowerInvariant());
            using (Mutex mutex = new Mutex(false, mutexName))
            {
                bool owned = false;
                try
                {
                    owned = mutex.WaitOne(0);
                    if (!owned)
                    {
                        FocusExistingWindow();
                        return 0;
                    }
                    return RunClient(baseDir, dataDir);
                }
                catch (Exception ex)
                {
                    Log("Unhandled client error: " + ex);
                    try { MessageBox.Show("Dict 客户端启动失败：\n" + ex.Message + "\n\n日志：" + logPath, "Dict 离线翻译", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
                    return 1;
                }
                finally
                {
                    if (owned) { try { mutex.ReleaseMutex(); } catch { } }
                }
            }
        }

        private static int RunClient(string baseDir, string dataDir)
        {
            string backendExe = Path.Combine(baseDir, "dict.exe");
            if (!File.Exists(backendExe)) throw new FileNotFoundException("找不到后端 dict.exe", backendExe);
            string browserExe = FindBrowser();
            if (browserExe == null) throw new Exception("未找到 Microsoft Edge 或 Google Chrome，无法打开桌面客户端窗口。");

            int port = GetFreePort();
            string url = "http://127.0.0.1:" + port.ToString();
            Process backend = null;
            Process browser = null;

            try
            {
                CreateKillOnCloseJob();
                Log("Starting backend on port " + port);
                backend = StartInJob(backendExe,
                    "-root " + QuoteArg(baseDir) + " -listen 127.0.0.1:" + port + " -open-browser=false" +
                    " -models " + QuoteArg(Path.Combine(baseDir, "models")) +
                    " -data " + QuoteArg(dataDir),
                    baseDir, true);

                if (!WaitBackend(backend, port, TimeSpan.FromSeconds(45)))
                {
                    throw new Exception("后端服务未在预期时间内就绪，请查看 data/logs/server.log 与 worker.log。");
                }
                Log("Backend is healthy");

                string profileDir = Path.Combine(dataDir, "client-profile");
            CleanupBrowserProfile(profileDir);
            RemoveSessionFile();
                Directory.CreateDirectory(profileDir);
                string browserArgs =
                    "--user-data-dir=" + QuoteArg(profileDir) +
                    " --app=" + QuoteArg(url + "/") +
                    " --window-size=1180,900" +
                    " --no-first-run --no-default-browser-check --disable-background-mode" +
                    " --disable-session-crashed-bubble --hide-crash-restore-bubble";
                // Chromium's initial launcher exits quickly and hands off to a child browser PID,
                // so use Process.Start for the browser and track the real HWND/profile below.
                ProcessStartInfo bsi = new ProcessStartInfo(browserExe, browserArgs);
                bsi.WorkingDirectory = baseDir;
                bsi.UseShellExecute = false;
                bsi.CreateNoWindow = false;
                browser = Process.Start(bsi);
                IntPtr hwnd = IntPtr.Zero;
                DateTime hwndDeadline = DateTime.UtcNow.AddSeconds(20);
                while (DateTime.UtcNow < hwndDeadline)
                {
                    if (backend.HasExited) break;
                    hwnd = FindAppWindow(profileDir);
                    if (hwnd != IntPtr.Zero) break;
                    Thread.Sleep(200);
                }
                if (hwnd == IntPtr.Zero) throw new Exception("客户端窗口未能创建，请检查 Microsoft Edge 是否可正常运行。");
                uint windowPid = 0;
                GetWindowThreadProcessId(hwnd, out windowPid);
                sessionBrowserPid = (int)windowPid;
                WriteSession(sessionBrowserPid, port, hwnd.ToInt64());
                Log("Client window opened; waiting for close. HWND=" + hwnd + " OwnerPID=" + sessionBrowserPid);

                while (true)
                {
                    Thread.Sleep(250);
                    bool backendExited = backend.HasExited;
                    bool windowGone = !IsWindow(hwnd);
                    if (backendExited || windowGone)
                    {
                        Log("Exit trigger: backendExited=" + backendExited + ", windowGone=" + windowGone);
                        break;
                    }
                }

                // If the user closed the window, ask Go to stop gracefully so Python can unload cleanly.
                if (!backend.HasExited) RequestBackendShutdown(port);
                if (!backend.HasExited) backend.WaitForExit(10000);
                Log("Backend exited=" + backend.HasExited);
                return 0;
            }
            catch (Exception ex)
            {
                Log("Client runtime error: " + ex);
                MessageBox.Show("Dict 客户端运行异常：\n" + ex.Message, "Dict 离线翻译", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            finally
            {
                // Closing the job handle kills every process still inside it (backend, Python workers, leftover browser).
                CloseJob();
                TryWaitOrKill(backend, 3000);
                TryWaitOrKill(browser, 3000);
                RemoveSessionFile();
                if (!string.IsNullOrEmpty(browserExe)) CleanupBrowserProfile(Path.Combine(dataDir, "client-profile"));
                Log("Desktop client fully stopped");
            }
        }

        private static Process StartInJob(string exe, string args, string workDir, bool hideConsole)
        {
            uint flags = CREATE_SUSPENDED | (hideConsole ? CREATE_NO_WINDOW : 0);
            STARTUPINFO si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION pi;
            string cmdLine = QuoteArg(exe) + " " + args;
            if (!CreateProcess(exe, cmdLine, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, workDir, ref si, out pi))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess failed for " + exe);
            }
            try
            {
                if (jobHandle != IntPtr.Zero && !AssignProcessToJobObject(jobHandle, pi.hProcess))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "AssignProcessToJobObject failed");
                }
                if (ResumeThread(pi.hThread) == 0xFFFFFFFF) throw new Win32Exception(Marshal.GetLastWin32Error(), "ResumeThread failed");
                return Process.GetProcessById(pi.dwProcessId);
            }
            catch
            {
                TerminateProcess(pi.hProcess, 1);
                throw;
            }
            finally
            {
                CloseHandle(pi.hProcess);
                CloseHandle(pi.hThread);
            }
        }

        private static bool WaitBackend(Process backend, int port, TimeSpan timeout)
        {
            DateTime end = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < end)
            {
                if (backend.HasExited) return false;
                HttpWebResponse resp = null;
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port.ToString() + "/healthz");
                    req.Method = "GET"; req.Timeout = 700; req.ReadWriteTimeout = 700; req.KeepAlive = false;
                    resp = (HttpWebResponse)req.GetResponse();
                    if (resp.StatusCode == HttpStatusCode.OK) return true;
                }
                catch { }
                finally { if (resp != null) resp.Close(); }
                Thread.Sleep(150);
            }
            return false;
        }

        private static void RequestBackendShutdown(int port)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port.ToString() + "/api/v1/local/shutdown");
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Timeout = 3000; req.ReadWriteTimeout = 3000; req.KeepAlive = false;
                byte[] body = Encoding.UTF8.GetBytes("{}");
                req.ContentLength = body.Length;
                using (Stream s = req.GetRequestStream()) { s.Write(body, 0, body.Length); }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) { }
            }
            catch (Exception ex) { Log("Shutdown request warning: " + ex.Message); }
        }

        private static void CreateKillOnCloseJob()
        {
            jobHandle = CreateJobObject(IntPtr.Zero, null);
            if (jobHandle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject failed");
            JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            IntPtr ptr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)));
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                uint size = (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                if (!SetInformationJobObject(jobHandle, JobObjectExtendedLimitInformation, ptr, size))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject failed");
                }
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        private static void CloseJob()
        {
            if (jobHandle != IntPtr.Zero)
            {
                CloseHandle(jobHandle);
                jobHandle = IntPtr.Zero;
            }
        }

        private static void TryWaitOrKill(Process p, int ms)
        {
            if (p == null) return;
            try
            {
                if (!p.HasExited) p.WaitForExit(ms);
                if (!p.HasExited) p.Kill();
            }
            catch { }
        }

        private static void FocusExistingWindow()
        {
            try
            {
                if (!File.Exists(sessionPath)) return;
                string[] lines = File.ReadAllLines(sessionPath);
                IntPtr hwnd = IntPtr.Zero;
                if (lines.Length >= 3) hwnd = new IntPtr(Convert.ToInt64(lines[2].Trim()));
                else if (lines.Length >= 1) { Process p = Process.GetProcessById(Convert.ToInt32(lines[0].Trim())); p.Refresh(); hwnd = p.MainWindowHandle; }
                if (hwnd != IntPtr.Zero && IsWindow(hwnd)) { ShowWindow(hwnd, SW_RESTORE); SetForegroundWindow(hwnd); }
            }
            catch { }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private static IntPtr FindAppWindow(string profileDir)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;
                uint pid = 0;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0) return true;
                try
                {
                    Process p = Process.GetProcessById((int)pid);
                    if (p.MainWindowHandle != hWnd) return true;
                    string name = p.ProcessName.ToLowerInvariant();
                    if (name != "msedge" && name != "chrome") return true;
                    string cmd = GetCommandLine((int)pid);
                    if (cmd != null && cmd.IndexOf(profileDir, StringComparison.OrdinalIgnoreCase) >= 0 && cmd.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        found = hWnd;
                        return false;
                    }
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static string GetCommandLine(int pid)
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE ProcessId = " + pid.ToString()))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        try { return Convert.ToString(obj["CommandLine"]); } finally { obj.Dispose(); }
                    }
                }
            }
            catch { }
            return null;
        }

        private static void CleanupBrowserProfile(string profileDir)
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='msedge.exe' OR Name='chrome.exe'"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        try
                        {
                            string cmd = Convert.ToString(obj["CommandLine"]);
                            if (cmd != null && cmd.IndexOf(profileDir, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                int pid = Convert.ToInt32(obj["ProcessId"]);
                                try { Process.GetProcessById(pid).Kill(); } catch { }
                            }
                        }
                        finally { obj.Dispose(); }
                    }
                }
            }
            catch (Exception ex) { Log("Profile cleanup warning: " + ex.Message); }
        }

        private static void WriteSession(int pid, int port, long hwnd)
        {
            string tmp = sessionPath + ".tmp";
            File.WriteAllText(tmp, pid.ToString() + Environment.NewLine + port.ToString() + Environment.NewLine + hwnd.ToString() + Environment.NewLine, Encoding.ASCII);
            if (File.Exists(sessionPath)) File.Delete(sessionPath);
            File.Move(tmp, sessionPath);
        }

        private static void RemoveSessionFile()
        {
            try { if (File.Exists(sessionPath)) File.Delete(sessionPath); } catch { }
        }

        private static string FindBrowser()
        {
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string[] candidates = new string[] {
                Path.Combine(pf86, "Microsoft\\Edge\\Application\\msedge.exe"),
                Path.Combine(pf, "Microsoft\\Edge\\Application\\msedge.exe"),
                Path.Combine(pf86, "Google\\Chrome\\Application\\chrome.exe"),
                Path.Combine(pf, "Google\\Chrome\\Application\\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google\\Chrome\\Application\\chrome.exe")
            };
            foreach (string c in candidates) if (File.Exists(c)) return c;
            return null;
        }

        private static int GetFreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static string QuoteArg(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            string v = value.TrimEnd('\\');
            return "\"" + v.Replace("\"", "\\\"") + "\"";
        }

        private static string ShortHash(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                return BitConverter.ToString(b, 0, 8).Replace("-", "");
            }
        }

        private static void Log(string line)
        {
            try { File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + line + Environment.NewLine, Encoding.UTF8); } catch { }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr hThread);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, uint len);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    }
}
