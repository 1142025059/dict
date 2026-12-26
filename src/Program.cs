using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Dict
{
    internal static class Program
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern uint RegisterWindowMessage(string message);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        internal static readonly int ShowWindowMessage =
            unchecked((int)RegisterWindowMessage("DictTranslationShowWindowMessage"));

        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\DictTranslationTool.SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    // 已有实例在运行：通知它把窗口唤到前台。
                    if (ShowWindowMessage != 0)
                    {
                        PostMessage(new IntPtr(0xFFFF), ShowWindowMessage, IntPtr.Zero, IntPtr.Zero);
                    }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }
}