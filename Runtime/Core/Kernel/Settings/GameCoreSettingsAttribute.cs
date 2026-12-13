using System;

namespace GameCore
{
    /// <summary>
    /// Shows every asset of this ScriptableObject type as a card on a page of the GameCore Hub
    /// (Window: GameCore > Dashboard), with its inspector embedded, so a game's settings and data assets
    /// are edited in one place without writing editor code.
    /// <para>
    /// The page is the path: <c>[GameCoreSettings("Game/Quest")]</c> puts the type on page "Quest" in the GAME group.
    /// Every type that names the same path shares the page. The first segment picks the sidebar group
    /// (Game, Core, Production, Security, Debug, UI, Packages); a path with one segment goes to Game for types
    /// declared under Assets and to Packages for types declared in a package.
    /// </para>
    /// <example>
    /// <code>
    /// [GameCoreSettings("Game/Quest", Order = 10, DefaultAssetPath = "Assets/_Game/Data/Quest/Resources/QuestCardSettings.asset")]
    /// public sealed class QuestCardSettings : ScriptableObject { ... }
    /// </code>
    /// </example>
    /// As for any ScriptableObject asset, the class must live in a .cs file of the same name.
    /// The attribute only carries metadata for the editor; it costs nothing at runtime.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GameCoreSettingsAttribute : Attribute
    {
        /// <summary>"Group/Page", e.g. "Game/Quest". A single segment ("Quest") is a page in the default group.</summary>
        public string Path { get; }

        /// <summary>Card title; defaults to the type name without a "Settings", "Config" or "SO" suffix ("Quest Card").</summary>
        public string Title { get; set; }

        /// <summary>Sorts cards on a page and pages in a group (lower first).</summary>
        public int Order { get; set; }

        /// <summary>Where "Create" proposes to save the asset when none exists, e.g. "Assets/_Game/Data/Quest/QuestCardSettings.asset".</summary>
        public string DefaultAssetPath { get; set; }

        /// <summary>One-line help shown under the card title.</summary>
        public string Description { get; set; }

        public GameCoreSettingsAttribute(string path)
        {
            Path = path ?? "";
        }
    }
}
