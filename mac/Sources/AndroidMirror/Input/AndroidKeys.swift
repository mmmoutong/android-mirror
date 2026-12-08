import AppKit

/// Android KeyEvent 常量（android.view.KeyEvent）。
enum AKey {
    static let home: Int32 = 3
    static let back: Int32 = 4
    static let dpadUp: Int32 = 19
    static let dpadDown: Int32 = 20
    static let dpadLeft: Int32 = 21
    static let dpadRight: Int32 = 22
    static let a: Int32 = 29
    static let c: Int32 = 31
    static let x: Int32 = 52
    static let z: Int32 = 54
    static let tab: Int32 = 61
    static let space: Int32 = 62
    static let enter: Int32 = 66
    static let del: Int32 = 67          // 退格
    static let pageUp: Int32 = 92
    static let pageDown: Int32 = 93
    static let forwardDel: Int32 = 112
    static let moveHome: Int32 = 122
    static let moveEnd: Int32 = 123
    static let appSwitch: Int32 = 187

    static let metaShift: UInt32 = 0x1 | 0x40       // META_SHIFT_ON | META_SHIFT_LEFT_ON
    static let metaAlt: UInt32 = 0x2 | 0x10         // META_ALT_ON | META_ALT_LEFT_ON
    static let metaCtrl: UInt32 = 0x1000 | 0x2000   // META_CTRL_ON | META_CTRL_LEFT_ON

    static func meta(from flags: NSEvent.ModifierFlags) -> UInt32 {
        var m: UInt32 = 0
        if flags.contains(.shift) { m |= metaShift }
        if flags.contains(.option) { m |= metaAlt }
        if flags.contains(.control) { m |= metaCtrl }
        return m
    }

    /// NSTextInputClient.doCommand(by:) 的编辑命令 → Android 按键 + 额外修饰键。
    /// 经过输入法后再映射，保证中文输入法候选状态下回车/退格由输入法处理。
    static func command(_ selector: Selector) -> (key: Int32, meta: UInt32)? {
        switch NSStringFromSelector(selector) {
        case "insertNewline:", "insertNewlineIgnoringFieldEditor:": return (enter, 0)
        case "insertLineBreak:": return (enter, metaShift)
        case "insertTab:", "insertTabIgnoringFieldEditor:": return (tab, 0)
        case "insertBacktab:": return (tab, metaShift)
        case "deleteBackward:", "deleteBackwardByDecomposingPreviousCharacter:": return (del, 0)
        case "deleteForward:": return (forwardDel, 0)
        case "deleteWordBackward:": return (del, metaCtrl)
        case "deleteWordForward:": return (forwardDel, metaCtrl)
        case "cancelOperation:": return (back, 0)                       // Esc = 返回
        case "moveLeft:": return (dpadLeft, 0)
        case "moveRight:": return (dpadRight, 0)
        case "moveUp:": return (dpadUp, 0)
        case "moveDown:": return (dpadDown, 0)
        case "moveLeftAndModifySelection:": return (dpadLeft, metaShift)
        case "moveRightAndModifySelection:": return (dpadRight, metaShift)
        case "moveUpAndModifySelection:": return (dpadUp, metaShift)
        case "moveDownAndModifySelection:": return (dpadDown, metaShift)
        case "moveWordLeft:": return (dpadLeft, metaCtrl)
        case "moveWordRight:": return (dpadRight, metaCtrl)
        case "moveWordLeftAndModifySelection:": return (dpadLeft, metaCtrl | metaShift)
        case "moveWordRightAndModifySelection:": return (dpadRight, metaCtrl | metaShift)
        case "moveToBeginningOfLine:", "moveToLeftEndOfLine:": return (moveHome, 0)
        case "moveToEndOfLine:", "moveToRightEndOfLine:": return (moveEnd, 0)
        case "moveToBeginningOfLineAndModifySelection:", "moveToLeftEndOfLineAndModifySelection:": return (moveHome, metaShift)
        case "moveToEndOfLineAndModifySelection:", "moveToRightEndOfLineAndModifySelection:": return (moveEnd, metaShift)
        case "moveToBeginningOfDocument:": return (moveHome, metaCtrl)
        case "moveToEndOfDocument:": return (moveEnd, metaCtrl)
        case "pageUp:", "scrollPageUp:": return (pageUp, 0)
        case "pageDown:", "scrollPageDown:": return (pageDown, 0)
        default: return nil
        }
    }
}
