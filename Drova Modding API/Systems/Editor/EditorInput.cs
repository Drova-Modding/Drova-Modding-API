using UnityEngine;

namespace Drova_Modding_API.Systems.Editor
{
    /// <summary>
    /// The mouse the in-game editors read for clicks in the world and in the graph. Normally the real one. A game run
    /// by the test agent takes only the mouse a scenario feeds: the legacy <see cref="Input"/> sees the desktop mouse
    /// even in a background window, so a click meant for another program would pick an NPC or drop a routine point.
    /// </summary>
    internal static class EditorInput
    {
        private static readonly int[] PressedFrame = [-1, -1, -1];
        private static Vector3 _position;

        /// <summary>
        /// Whether the mouse comes from <see cref="Move"/> and <see cref="Press"/> instead of the device.
        /// </summary>
        internal static bool Scripted { get; set; }

        /// <summary>
        /// The pointer in screen pixels from the bottom left, as <see cref="Input.mousePosition"/>.
        /// </summary>
        internal static Vector3 MousePosition => Scripted ? _position : Input.mousePosition;

        /// <summary>
        /// Whether the button went down this frame, as <see cref="Input.GetMouseButtonDown"/>.
        /// </summary>
        internal static bool GetMouseButtonDown(int button)
            => Scripted ? Time.frameCount == PressedFrame[button] : Input.GetMouseButtonDown(button);

        /// <summary>
        /// Puts the scripted pointer at a GUI position (pixels from the top left).
        /// </summary>
        internal static void Move(Vector2 guiPosition) => _position = new Vector3(guiPosition.x, Screen.height - guiPosition.y, 0f);

        /// <summary>
        /// Presses a button of the scripted mouse for the next frame, the first one every component sees in full.
        /// </summary>
        internal static void Press(int button) => PressedFrame[button] = Time.frameCount + 1;
    }
}
