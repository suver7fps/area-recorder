using System.Diagnostics;
using Microsoft.Toolkit.Uwp.Notifications;

namespace AreaRecorder;

/// The app has no main window: it lives in the background and reacts to Ctrl+Shift+6.
sealed class AppController : ApplicationContext
{
    enum State { Idle, Selecting, Configuring, Starting, Recording, Finishing }

    const uint VK_6 = 0x36;

    readonly Settings settings = Settings.Load();
    readonly HotKey hotKey;
    readonly List<SelectionForm> overlays = new();
    State state = State.Idle;
    FrameWindow? frame;
    ControlPanel? panel;
    Recorder? recorder;
    (Rectangle Rect, Screen Screen)? selection;

    public AppController()
    {
        hotKey = new HotKey(Native.MOD_CONTROL | Native.MOD_SHIFT, VK_6, OnHotKey);
        if (!hotKey.IsRegistered)
            Message("Сочетание Ctrl+Shift+6 занято другим приложением. Освободите его и перезапустите Area Recorder.",
                    MessageBoxIcon.Warning);

        ToastNotificationManagerCompat.OnActivated += e =>
        {
            var args = ToastArguments.Parse(e.Argument);
            if (args.TryGetValue("path", out string path) && File.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
        };

        if (!settings.WelcomeShown)
        {
            settings.WelcomeShown = true;
            settings.Save();
            Message("""
                    Area Recorder запущен.

                    Нажмите Ctrl+Shift+6 и выделите область мышкой.
                    В появившейся панели выберите звук и нажмите «Запись» (или Enter, или ещё раз Ctrl+Shift+6).
                    Остановить запись — снова Ctrl+Shift+6. Видео сохранится на рабочий стол.

                    Значка на панели задач и в трее нет. Выйти — кнопка «Выйти» в панели.
                    """, MessageBoxIcon.Information);
        }
    }

    void OnHotKey()
    {
        switch (state)
        {
            case State.Idle: BeginSelection(); break;
            case State.Selecting: CancelAll(); break;
            case State.Configuring: StartRecording(); break;
            case State.Recording: StopRecording(); break;
        }
    }

    void BeginSelection()
    {
        state = State.Selecting;
        foreach (var screen in Screen.AllScreens)
        {
            var form = new SelectionForm(screen, OnSelected, CancelAll);
            overlays.Add(form);
            form.Show();
        }
        var active = overlays.FirstOrDefault(f => f.Bounds.Contains(Cursor.Position)) ?? overlays.FirstOrDefault();
        if (active != null)
        {
            Native.SetForegroundWindow(active.Handle);
            active.Activate();
        }
    }

    void CloseOverlays()
    {
        foreach (var o in overlays) { o.Close(); o.Dispose(); }
        overlays.Clear();
    }

    void OnSelected(Rectangle rect, Screen screen)
    {
        CloseOverlays();
        selection = (rect, screen);
        state = State.Configuring;

        frame = new FrameWindow(rect);
        frame.Show();

        panel = new ControlPanel(settings.AudioMode, rect, screen);
        panel.RecordClicked += StartRecording;
        panel.CancelClicked += CancelAll;
        panel.StopClicked += StopRecording;
        panel.QuitClicked += Quit;
        panel.Show();
        Native.SetForegroundWindow(panel.Handle);
        panel.Activate();
    }

    async void StartRecording()
    {
        if (state != State.Configuring || selection is not { } sel || panel == null) return;
        var mode = panel.SelectedMode;
        settings.AudioMode = mode;
        settings.Save();
        state = State.Starting;
        panel.SetBusy(true);

        var rec = new Recorder(sel.Screen, sel.Rect, mode);
        try
        {
            await rec.StartAsync();
            recorder = rec;
            state = State.Recording;
            frame?.SetRecording(true);
            panel?.SwitchToRecording();
        }
        catch (Exception e)
        {
            CancelAll();
            Message("Не удалось начать запись.\n\n" + e.Message, MessageBoxIcon.Error);
        }
    }

    async void StopRecording()
    {
        if (state != State.Recording || recorder == null) return;
        state = State.Finishing;
        ClosePanelAndFrame();
        var rec = recorder;
        recorder = null;
        try
        {
            var path = await rec.StopAsync();
            new ToastContentBuilder()
                .AddArgument("path", path)
                .AddText("Запись сохранена")
                .AddText(Path.GetFileName(path))
                .Show();
        }
        catch (Exception e)
        {
            Message("Не удалось сохранить запись.\n\n" + e.Message, MessageBoxIcon.Error);
        }
        selection = null;
        state = State.Idle;
    }

    void ClosePanelAndFrame()
    {
        panel?.Close();
        panel?.Dispose();
        panel = null;
        frame?.Close();
        frame?.Dispose();
        frame = null;
    }

    void CancelAll()
    {
        CloseOverlays();
        ClosePanelAndFrame();
        selection = null;
        state = State.Idle;
    }

    void Quit()
    {
        CancelAll();
        hotKey.Dispose();
        ExitThread();
    }

    static void Message(string text, MessageBoxIcon icon) =>
        MessageBox.Show(text, "Area Recorder", MessageBoxButtons.OK, icon,
                        MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
}
