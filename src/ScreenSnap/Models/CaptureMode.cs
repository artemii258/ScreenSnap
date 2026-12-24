namespace ScreenSnap.Models;

public enum CaptureMode
{
    Region,
    WindowPicker,
    ActiveWindow,
    FullScreen
}

public enum AfterCaptureAction
{
    ShowQuickToolbar,
    OpenEditor,
    CopyToClipboard,
    SaveToFile
}

public enum SaveImageFormat
{
    Png,
    Jpeg,
    Bmp
}
