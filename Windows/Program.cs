namespace AreaRecorder;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "AreaRecorder.SingleInstance", out bool first);
        if (!first) return;

        ApplicationConfiguration.Initialize(); // Per-Monitor-V2 DPI from the .csproj
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Application.Run(new AppController());
    }
}
