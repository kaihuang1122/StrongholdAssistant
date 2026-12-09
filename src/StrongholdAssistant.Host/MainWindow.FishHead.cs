using System.Windows.Interop;
using ASPAssistant.Core.Interop;

namespace StrongholdAssistant.Host;

// 鱼头计算器快捷键：和「识别场上」同一套双路径——游戏以管理员身份运行、低级钩子收不到时注册系统热键（id 5），
// 否则走低级键盘钩子。只推送 fishHotkey 给界面，界面再调 computeFishHead；不激活助手窗口。
public partial class MainWindow
{
    private const int FishHotkeyId = 5;
    private readonly RouteHotkeyRouter _fishHotkeyRouter = new();
    private readonly RouteSystemHotkey _fishSystemHotkey = new();

    private void RefreshFishHotkey()
    {
        _fishHotkeyRouter.Reset();
        Action unregister = () => User32.UnregisterHotKey(new WindowInteropHelper(this).Handle, FishHotkeyId);
        if (HotkeyParser.Parse(_api.Settings.FishHotkey) is { } fishKey)
            _fishSystemHotkey.Configure(_keysBlocked, fishKey,
                key => RegisterSettingsHotkey(FishHotkeyId, key, "鱼头计算器", _api.Settings.FishHotkey), unregister, _ => { });
        else _fishSystemHotkey.Dispose(unregister);
    }

    private void ObserveFishHotkey(uint key, bool down, IntPtr foreground, IntPtr game, IntPtr hwnd, uint modifiers)
    {
        if (!_keysBlocked && HotkeyParser.Parse(_api.Settings.FishHotkey) is { } fishKey
            && _fishHotkeyRouter.Observe(key, down, foreground, game, hwnd, fishKey, modifiers) == true)
            _api.PublishFishHotkey();
    }

    private bool HandleFishHotkeyMessage(int message, IntPtr wParam)
    {
        if (message != User32.WM_HOTKEY || wParam.ToInt32() != FishHotkeyId) return false;
        _fishSystemHotkey.Tap(_api.PublishFishHotkey);
        return true;
    }
}
