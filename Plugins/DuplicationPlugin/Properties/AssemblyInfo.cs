using CharacterDuplicatorPlugin;
using Frosty.Core.Attributes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;

[assembly: ComVisible(false)]

[assembly: ThemeInfo(
    ResourceDictionaryLocation.None,
    ResourceDictionaryLocation.SourceAssembly
)]

[assembly: Guid("4b612468-9b6a-4304-88a5-055c3575eb3d")]

[assembly: PluginDisplayName("Character Duplicator")]
[assembly: PluginAuthor("Mophead & SerSavage")]
[assembly: PluginVersion("1.0.2.0")]

[assembly: RegisterMenuExtension(typeof(CharacterDuplicatorMenuExtension))]
