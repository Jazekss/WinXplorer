using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WinXplorer.Views
{
    /// <summary>
    /// Every text box in the app: a double click selects one word of a name (stopping at spaces, dots, _ - ( ) [ ] and the like),
    /// a triple click selects everything.
    /// </summary>
    internal static class TextBoxClicks
    {
        public static void Register() =>
            EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown), true);

        private static void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not TextBox box || e.ClickCount < 2 || Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.ClickCount >= 3) { box.SelectAll(); e.Handled = true; return; }
            int at = box.GetCharacterIndexFromPoint(e.GetPosition(box), true);
            var t = box.Text;
            if (at < 0 || t.Length == 0) return;
            if (at >= t.Length) at = t.Length - 1;
            // clicked just behind the word's last letter: that word
            if (!IsWord(t[at]) && at > 0 && IsWord(t[at - 1])) at--;
            int s = at, end = at + 1;
            if (IsWord(t[at]))
            {
                while (s > 0 && IsWord(t[s - 1])) s--;
                while (end < t.Length && IsWord(t[end])) end++;
            }
            box.Focus();
            box.Select(s, end - s);
            e.Handled = true;
        }

        private static bool IsWord(char c) => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark;
    }
}
