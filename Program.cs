using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProyectoProgramables
{
    internal static class Program
    {
        /// <summary>
        /// Punto de entrada principal para la aplicación.
        /// </summary>
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Global exception handlers to show errors in a MessageBox and avoid silent loops
            Application.ThreadException += (sender, e) =>
            {
                ExceptionHandler.HandleException(e.Exception, false);
            };

            AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                ExceptionHandler.HandleException(ex ?? new Exception("Unhandled exception (non-CLS)") , true);
            };

            TaskScheduler.UnobservedTaskException += (sender, e) =>
            {
                ExceptionHandler.HandleException(e.Exception, false);
                e.SetObserved();
            };

            Application.Run(new Form1());
        }
    }

    internal static class ExceptionHandler
    {
        public static void HandleException(Exception ex, bool isTerminating)
        {
            try
            {
                // Try to marshal to UI thread if a form exists
                Form ui = null;
                try { ui = Application.OpenForms.Cast<Form>().FirstOrDefault(); } catch { ui = null; }

                Action show = () => ShowAndMaybeExit(ex, isTerminating);

                if (ui != null && ui.IsHandleCreated)
                {
                    try { ui.BeginInvoke(show); return; } catch { }
                }

                // fallback
                show();
            }
            catch
            {
                // Worst case - ensure process exits when terminating
                if (isTerminating) Environment.Exit(1);
            }
        }

        private static void ShowAndMaybeExit(Exception ex, bool isTerminating)
        {
            try
            {
                var msg = $"Se produjo una excepción inesperada:\n{ex.Message}\n\n¿Desea cerrar la aplicación?\n\nDetalles:\n{ex}";
                var result = MessageBox.Show(msg, "Error inesperado", MessageBoxButtons.YesNo, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1);
                if (result == DialogResult.Yes)
                {
                    try { Application.Exit(); } catch { }
                    if (isTerminating) Environment.Exit(1);
                }
            }
            catch
            {
                if (isTerminating) Environment.Exit(1);
            }
        }
    }
}
