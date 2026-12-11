namespace Scarlett.Pages
{
    // Scarlett's own toast for a new unlock. The achievement pages are GameOptionsPanels' (Surfaces/GameOptions).
    public sealed partial class ShellPage
    {
        /// <summary>Scarlett's own toast, for an unlock while Scarlett is in front (the pop-up shows over games only).</summary>
        internal void ShowAchievementToast(string text) => ShowToast(text);
    }
}
