using System;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AirAsrClient
{
    internal static class Program
    {
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void EnablePerMonitorDpi()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                {
                    SetProcessDPIAware();
                }
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\AirAsrClientSingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                EnablePerMonitorDpi();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                LocalConfig config = LocalStore.LoadConfig();
                CloudCache cache = LocalStore.LoadCloudCache();

                SettingsForm form = null;
                DictationController controller = null;

                Control dummy = new Control();
                dummy.CreateControl();

                controller = new DictationController(config, cache, dummy);
                form = new SettingsForm(config, cache, controller);
                if (form.IsHandleCreated)
                {
                    controller.AttachWindow(form.Handle);
                }
                else
                {
                    form.HandleCreated += delegate
                    {
                        controller.AttachWindow(form.Handle);
                    };
                }

                Application.Run(form);

                controller.Dispose();
                dummy.Dispose();
            }
        }
    }
}
