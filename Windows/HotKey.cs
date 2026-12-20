namespace AreaRecorder;

/// Global hotkey via RegisterHotKey on a hidden message-only window.
sealed class HotKey : NativeWindow, IDisposable
{
    const int Id = 1;
    readonly Action onPress;

    public bool IsRegistered { get; }

    public HotKey(uint modifiers, uint virtualKey, Action onPress)
    {
        this.onPress = onPress;
        CreateHandle(new CreateParams { Parent = Native.HWND_MESSAGE });
        IsRegistered = Native.RegisterHotKey(Handle, Id, modifiers | Native.MOD_NOREPEAT, virtualKey);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == Id) onPress();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            Native.UnregisterHotKey(Handle, Id);
            DestroyHandle();
        }
    }
}
