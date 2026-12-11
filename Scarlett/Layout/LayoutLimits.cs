namespace Scarlett.Layout
{
    /// <summary>
    /// The bounds a theme package is held to while it is read and checked (docs/layout-renderer.md, "Loading and
    /// validating a package"). They are kept in one place so the parser, the validator, the loader and the docs agree.
    /// </summary>
    internal static class LayoutLimits
    {
        /// <summary>How deep a layout's or a template's tree of nodes may go; the root is at depth 1.</summary>
        public const int MaxNodeDepth = 12;

        /// <summary>How many nodes one variant of a layout may have.</summary>
        public const int MaxLayoutNodes = 400;

        /// <summary>How many nodes one template may have.</summary>
        public const int MaxTemplateNodes = 60;

        /// <summary>
        /// How many items a <c>list</c> draws. Lists aren't virtualised yet: every item is drawn, which is fine for Home's
        /// row (at most 30 games) and is capped here so a longer feed can't build hundreds of templates. Items past it
        /// aren't drawn, and that is logged once per list.
        /// </summary>
        public const int MaxListItems = 30;

        /// <summary>The largest file the loader reads from a package, in bytes.</summary>
        public const int MaxFileBytes = 512 * 1024;

        /// <summary>How deep JSON may nest while it is read; enough for the node depth above with room for properties.</summary>
        public const int MaxJsonDepth = 64;

        /// <summary>How many packages a theme's chain of bases may hold, the theme itself included.</summary>
        public const int MaxBaseChain = 4;

        /// <summary>
        /// The newest theme contract version this Scarlett reads (manifest and theme.json <c>apiVersion</c>). It reads
        /// every version from <see cref="MinApiVersion"/> up to this one; a theme written for a newer one needs a newer
        /// Scarlett.
        /// </summary>
        public const int ApiVersion = 1;

        /// <summary>The oldest theme contract version this Scarlett still reads.</summary>
        public const int MinApiVersion = 1;

        /// <summary>The manifest format this Scarlett reads (<c>schemaVersion</c>).</summary>
        public const int SchemaVersion = 1;
    }
}
