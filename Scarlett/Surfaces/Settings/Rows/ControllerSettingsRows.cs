using Scarlett.Services;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Controller, the controller map editor's category. It has no rows: its page is the picture of the
    /// controller (<see cref="ControllerPages"/>), whose pages open inside Settings.
    /// </summary>
    internal sealed class ControllerSettingsRows : SettingsRowsBase
    {
        /// <summary>The controller map editor: its picture page is the category's own.</summary>
        private readonly ControllerPages _controller;

        public ControllerSettingsRows(SettingsRowsContext context, ControllerPages controller) : base(context) => _controller = controller;

        public override void Register() =>
            AddCategory(SettingsViewModel.ControllerId, rail: 800, hub: 600, () =>
            {
                // Settings is opening: it starts on the Global map, unless it was opened for the Desktop map. Said here as
                // well as by the page (ControllerPages.ControllerCategoryPage), which is only made once it is shown.
                if (Settings.Active == null && !ControllerMap.EditingDesktop) ControllerMap.Edit(null);
                return new(L10n.Get("Controller"), "\uE7FC", ControllerSummary, _controller.ControllerCategoryPage);
            });

        /// <summary>The map being edited: "Global", "In games", "Desktop map", or "{game} · {n} changed" (the picture page's header).</summary>
        private static string ControllerSummary() => ControllerMap.EditingTitle;
    }
}
