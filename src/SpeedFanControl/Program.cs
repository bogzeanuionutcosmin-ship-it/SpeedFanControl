using System.Threading;
namespace SpeedFanControl;
internal static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, @"Local\SpeedFanControl-v1", out bool first);
        if (!first)
        {
            MessageBox.Show("SpeedFanControl rulează deja în această sesiune.");
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MonitorForm());
    }
}
