using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace PPDEditor
{
    /// <summary>
    /// ショートカットキーを割り当てられるコマンドです。
    /// </summary>
    /// <remarks>
    /// 名前をショートカットのファイルに保存し、設定のダイアログでは名前を言語のファイルのキーにして表示する（名前は変えない）。
    /// </remarks>
    public enum ShortcutType
    {
        None = 0,
        Left0,
        Left1,
        Left2,
        Left3,
        Left4,
        Left5,
        Left6,
        Left7,
        Right0,
        Right1,
        Right2,
        Right3,
        Right4,
        Right5,
        Right6,
        Right7,
        Up0,
        Up1,
        Up2,
        Up3,
        Up4,
        Up5,
        Up6,
        Up7,
        Down0,
        Down1,
        Down2,
        Down3,
        Down4,
        Down5,
        Down6,
        Down7,
        DeleteMark,
        Next,
        Previous,
        NextAll,
        PreviousAll,
        CopyAngle,
        CopyPosition,
        Fusion,
        Defusion,
        Undo,
        Redo,
        CopyMark,
        ClearCopyBuffer,
        InterpolateAngleClockwise,
        InterpolateAngleUnclockwise,
        InterpolatePosition,
        AssignID,
        DeassignID,
        SwapLine,
        ForceFitLayer,
        ForceFitSelection,
        AutoPlaceSelection,
        AutoPlaceLayer,
        ShowAutoPlacementSettings,
        Custom = Int32.MaxValue,
    }

    public class ShortcutManager
    {
        readonly List<ShortcutInfo> list;

        public ShortcutManager()
        {
            list = [];
        }

        public void RegisterShortcut(ShortcutInfo shortcutInfo)
        {
            list.Add(shortcutInfo);
        }

        public void ClearShortcut()
        {
            list.Clear();
        }

        public ShortcutInfo GetShortcut(Keys key, bool control, bool shift, bool alt)
        {
            foreach (ShortcutInfo info in list)
            {
                if (info.Key == key && info.Shift == shift && info.Control == control && info.Alt == alt)
                {
                    return info;
                }
            }

            return null;
        }

        public ShortcutInfo[] Shortcuts
        {
            get
            {
                return [.. list];
            }
        }
    }
}
