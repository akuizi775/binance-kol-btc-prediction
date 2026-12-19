using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace FuturesRadar;

public static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && (args[0] == "--cli" || args[0] == "/cli"))
        {
            AttachConsole(-1);
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            try
            {
                return CliRunner.Run(args.Skip(1).ToArray());
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("error: " + ex.Message);
                return 1;
            }
        }

        var logPath = Path.Combine(AppContext.BaseDirectory, "startup.log");
        try
        {
            File.AppendAllText(logPath, $"{DateTime.Now:O} enter{Environment.NewLine}");
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) =>
            {
                try { File.AppendAllText(logPath, $"{DateTime.Now:O} UI-EX {e.Exception}{Environment.NewLine}"); } catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                try { File.AppendAllText(logPath, $"{DateTime.Now:O} DOMAIN-EX {e.ExceptionObject}{Environment.NewLine}"); } catch { }
            };
            File.AppendAllText(logPath, $"{DateTime.Now:O} init-ok{Environment.NewLine}");
            var form = new MainForm();
            File.AppendAllText(logPath, $"{DateTime.Now:O} form-ok{Environment.NewLine}");
            Application.Run(form);
            File.AppendAllText(logPath, $"{DateTime.Now:O} closed{Environment.NewLine}");
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(logPath, $"{DateTime.Now:O} CRASH {ex}{Environment.NewLine}"); } catch { }
            throw;
        }
        return 0;
    }
}
