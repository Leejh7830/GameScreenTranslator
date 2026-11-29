using System.Runtime.InteropServices;

namespace GameScreenTranslator.Services;

public sealed class GlobalHotkeyManager : IDisposable
{
    public const int WmHotkey = 0x0312;

    [Flags]
    public enum KeyModifiers : uint
    {
        None = 0x0000,
        Alt = 0x0001,
        Control = 0x0002,
        Shift = 0x0004,
        Win = 0x0008,
        NoRepeat = 0x4000
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly IntPtr _windowHandle;
    private readonly List<int> _registeredIds = new();

    public GlobalHotkeyManager(IntPtr windowHandle)
    {
        _windowHandle = windowHandle;
    }

    public bool Register(int id, KeyModifiers modifiers, Keys key)
    {
        var ok = RegisterHotKey(_windowHandle, id, (uint)(modifiers | KeyModifiers.NoRepeat), (uint)key);
        if (ok && !_registeredIds.Contains(id))
            _registeredIds.Add(id);
        return ok;
    }

    public void UnregisterAll()
    {
        foreach (var id in _registeredIds)
        {
            UnregisterHotKey(_windowHandle, id);
        }
        _registeredIds.Clear();
    }

    public void Dispose() => UnregisterAll();
}
