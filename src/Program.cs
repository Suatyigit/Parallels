using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows;

namespace ParallelsApp
{
    public static class Program
    {
        private static Mutex _instanceMutex;

        [STAThread]
        public static void Main(string[] args)
        {
            ConfigureNetwork();

            bool createdNew = false;
            _instanceMutex = new Mutex(true, "Local\\ParallelsDownloader_SingleInstance_v1", out createdNew);

            if (!createdNew)
            {
                NotifyExistingInstance(args);
                return;
            }

            try
            {
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;

                app.DispatcherUnhandledException += delegate(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                {
                    MessageBox.Show(
                        "Beklenmeyen bir hata oluştu:\n" + e.Exception.Message,
                        "Parallels",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    e.Handled = true;
                };

                MainWindow window = new MainWindow(args);
                app.Run(window);
            }
            finally
            {
                if (_instanceMutex != null)
                {
                    try { _instanceMutex.ReleaseMutex(); } catch { }
                    _instanceMutex.Dispose();
                }
            }
        }

        public static void ConfigureNetwork()
        {
            WebRequest.DefaultWebProxy = null;
            ServicePointManager.DefaultConnectionLimit = 512;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;
            ServicePointManager.CheckCertificateRevocationList = false;
            ServicePointManager.MaxServicePointIdleTime = 30000;

            SecurityProtocolType protocols = SecurityProtocolType.Tls | (SecurityProtocolType)768 | (SecurityProtocolType)3072;
            try
            {
                ServicePointManager.SecurityProtocol = protocols | (SecurityProtocolType)12288;
            }
            catch
            {
                ServicePointManager.SecurityProtocol = protocols;
            }
        }

        private static void NotifyExistingInstance(string[] args)
        {
            try
            {
                string endpoint = "http://127.0.0.1:" + LocalBridgeServer.DefaultPort + "/focus";
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(endpoint);
                req.Proxy = null;
                req.Method = "POST";
                req.Timeout = 1500;
                req.ContentLength = 0;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                }
            }
            catch
            {
            }
        }
    }
}
