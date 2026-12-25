using System.Drawing;
using System.Windows.Forms;

namespace TailSend.App;

internal static class Program
{
    [STAThread]
    private static void Main()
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

        Application.Run(new MainForm());
    }
}
