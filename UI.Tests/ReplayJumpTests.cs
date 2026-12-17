using Composition.Input;
using Microsoft.Xna.Framework.Input;
using System;
using UI.Video;
using Xunit;

namespace UI.Tests
{
    /// <summary>
    /// Time jumps <see cref="ReplayNode"/> makes for a key press, with the default keyboard shortcuts.
    /// </summary>
    public class ReplayJumpTests
    {
        private readonly KeyboardShortcuts shortcuts = new KeyboardShortcuts();

        [Fact]
        public void Plus5SecondsShortcutJumpsForward5Seconds()
        {
            Assert.Equal(TimeSpan.FromSeconds(5), ReplayNode.GetJump(shortcuts, Press(shortcuts.ReplayPlus5Seconds)));
        }

        [Fact]
        public void Minus5SecondsShortcutJumpsBack5Seconds()
        {
            Assert.Equal(TimeSpan.FromSeconds(-5), ReplayNode.GetJump(shortcuts, Press(shortcuts.ReplayMinus5Seconds)));
        }

        [Fact]
        public void FrameStepShortcutsDoNotJump()
        {
            Assert.Null(ReplayNode.GetJump(shortcuts, Press(shortcuts.ReplayNextFrame)));
            Assert.Null(ReplayNode.GetJump(shortcuts, Press(shortcuts.ReplayPrevFrame)));
        }

        private static KeyboardInputEvent Press(Tools.ShortcutKey key)
        {
            return new KeyboardInputEvent(ButtonStates.Pressed, key.Key, key.ShiftKey, key.ControlKey, key.AltKey);
        }
    }
}
