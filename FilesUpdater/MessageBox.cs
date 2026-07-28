using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FilesUpdater
{
    public enum DialogResult
    {
        None = 0,
        OK = 1,
        Cancel = 2,
        Abort = 3,
        Retry = 4,
        Ignore = 5,
        Yes = 6,
        No = 7
    }

    public enum MessageBoxButtons
    {
        OK = 0,
        OKCancel = 1,
        AbortRetryIgnore = 2,
        YesNoCancel = 3,
        YesNo = 4,
        RetryCancel = 5
    }

    public enum MessageBoxIcon
    {
        None = 0,
        Error = 16,
        Question = 32,
        Warning = 48,
        Information = 64
    }

    public static class MessageBox
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        public static DialogResult Show(string text, string caption = "", MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                uint flags = (uint)buttons | (uint)icon;
                int res = MessageBoxW(IntPtr.Zero, text, caption, flags);
                return (DialogResult)res;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return ShowLinux(text, caption, buttons, icon);
            }

            return ShowConsoleFallback(text, caption, buttons);
        }

        private static DialogResult ShowLinux(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            string typeFlag = icon switch
            {
                MessageBoxIcon.Question => "--question",
                MessageBoxIcon.Error => "--error",
                MessageBoxIcon.Warning => "--warning",
                _ => "--info"
            };

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "zenity",
                    Arguments = $"{typeFlag} --title=\"{caption}\" --text=\"{text}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    proc.WaitForExit();
                    if (buttons == MessageBoxButtons.OKCancel || buttons == MessageBoxButtons.YesNo || buttons == MessageBoxButtons.RetryCancel)
                    {
                        return proc.ExitCode == 0 ? (buttons == MessageBoxButtons.RetryCancel ? DialogResult.Retry : DialogResult.OK) : DialogResult.Cancel;
                    }
                    return DialogResult.OK;
                }
            }
            catch { }

            return ShowConsoleFallback(text, caption, buttons);
        }

        private static DialogResult ShowConsoleFallback(string text, string caption, MessageBoxButtons buttons)
        {
            Console.WriteLine($"\n=== {caption} ===");
            Console.WriteLine(text);

            if (buttons == MessageBoxButtons.OK)
            {
                Console.WriteLine("Press ENTER to continue...");
                Console.ReadLine();
                return DialogResult.OK;
            }

            if (buttons == MessageBoxButtons.OKCancel || buttons == MessageBoxButtons.YesNo)
            {
                Console.Write("Proceed? (y/n): ");
                string? input = Console.ReadLine();
                return input?.Trim().ToLower() == "y" ? DialogResult.OK : DialogResult.Cancel;
            }

            if (buttons == MessageBoxButtons.RetryCancel)
            {
                Console.Write("Retry? (y/n): ");
                string? input = Console.ReadLine();
                return input?.Trim().ToLower() == "y" ? DialogResult.Retry : DialogResult.Cancel;
            }

            return DialogResult.OK;
        }
    }
}
