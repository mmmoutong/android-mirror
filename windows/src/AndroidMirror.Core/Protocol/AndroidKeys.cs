namespace AndroidMirror.Protocol;

/// <summary>Android KeyEvent 常量（android.view.KeyEvent）。</summary>
public static class AKey
{
    public const int Home = 3;
    public const int Back = 4;
    public const int DpadUp = 19;
    public const int DpadDown = 20;
    public const int DpadLeft = 21;
    public const int DpadRight = 22;
    public const int A = 29;
    public const int C = 31;
    public const int X = 52;
    public const int Z = 54;
    public const int Tab = 61;
    public const int Space = 62;
    public const int Enter = 66;
    public const int Del = 67;          // 退格
    public const int PageUp = 92;
    public const int PageDown = 93;
    public const int Escape = 111;
    public const int ForwardDel = 112;
    public const int MoveHome = 122;
    public const int MoveEnd = 123;
    public const int AppSwitch = 187;

    public const uint MetaShift = 0x1 | 0x40;       // META_SHIFT_ON | META_SHIFT_LEFT_ON
    public const uint MetaAlt = 0x2 | 0x10;         // META_ALT_ON | META_ALT_LEFT_ON
    public const uint MetaCtrl = 0x1000 | 0x2000;   // META_CTRL_ON | META_CTRL_LEFT_ON
}
