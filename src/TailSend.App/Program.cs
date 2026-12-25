using System.Drawing;
using System.Windows.Forms;

namespace TailSend.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetDefaultFont(new Font("Segoe UI", 9F));

        Application.ThreadException += (_, args) =>
        {
            MessageBox.Show(
                "Непредвиденная ошибка:\n\n" + args.Exception.Message,
                "TailSend",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        var initialPaths = new List<string>();
        if (args.Length >= 2 && string.Equals(args[0], "--add", StringComparison.OrdinalIgnoreCase))
        {
            initialPaths.AddRange(args.Skip(1).Where(path => !string.IsNullOrWhiteSpace(path)));
        }

        Application.Run(new MainForm(initialPaths));
    }
}
