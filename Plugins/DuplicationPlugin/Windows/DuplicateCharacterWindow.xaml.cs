using Frosty.Controls;
using Frosty.Core;
using Frosty.Core.Windows;
using FrostySdk.Managers;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace DuplicationPlugin.Windows
{
    /// <summary>
    /// Interaction logic for DuplicateCharacterWindow.xaml
    /// Provides the View > Duplicate Character dialog.
    /// Author: SerSavage (v1.0.1.0)
    /// </summary>
    public partial class DuplicateCharacterWindow : FrostyDockableWindow
    {
        // ── Results read by the caller ─────────────────────────────────────
        public string ReferenceCharacter    { get; private set; }
        public string CharacterType         { get; private set; }
        public string GameplayIdentifier    { get; private set; }
        public string DisplayName           { get; private set; }
        public string FileName              { get; private set; }

        public string RootDirectory            { get; private set; }
        public string KitDirectory             { get; private set; }
        public string AutoplayerKitDirectory   { get; private set; }
        public string PrefabsDirectory         { get; private set; }
        public string HealthAffectorsDirectory { get; private set; }
        public string VurDirectory             { get; private set; }
        public string MetadataDirectory        { get; private set; }
        public string PortraitDirectory        { get; private set; }

        public bool CreateAutoPlayerVersion { get; private set; }
        public bool DuplicateBlueprints     { get; private set; }
        public bool DuplicateVURs           { get; private set; }
        public bool DuplicateSingleVUR      { get; private set; }
        public bool DuplicateAudio          { get; private set; }
        public bool PatchVoiceOverLogic     { get; private set; }

        private static readonly string[] KnownCharacterTypes =
            { "Hero", "Villain", "Officer", "Assault", "Heavy", "Specialist" };

        public DuplicateCharacterWindow()
        {
            InitializeComponent();
            PopulateCharacterDropdown();
            PopulateCharacterTypeDropdown();
            PopulateGameplayIdentifierDropdown();
            SetDefaults();
        }

        private void PopulateCharacterDropdown()
        {
            var kits = App.AssetManager.EnumerateEbx()
                .Where(e => e.Filename.StartsWith("Kit_", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Filename)
                .Distinct()
                .OrderBy(n => n)
                .ToList();

            referenceCharacterCombo.ItemsSource = kits;
            if (kits.Count > 0)
                referenceCharacterCombo.SelectedIndex = 0;
        }

        private void PopulateCharacterTypeDropdown()
        {
            characterTypeCombo.ItemsSource  = KnownCharacterTypes;
            characterTypeCombo.SelectedItem = "Hero";
        }

        private void PopulateGameplayIdentifierDropdown()
        {
            gameplayIdentifierCombo.ItemsSource  = new[] { "New Identifier", "Existing Identifier" };
            gameplayIdentifierCombo.SelectedIndex = 0;
        }

        private void SetDefaults()
        {
            rootDirectoryBox.Text          = "A0_Mod";
            kitDirectoryBox.Text           = "Kits";
            autoplayerKitDirectoryBox.Text = "Autoplayer";
            prefabsDirectoryBox.Text       = "Prefabs";
            healthDirectoryBox.Text        = "Health";
            vurDirectoryBox.Text           = "Appearances";
            metadataDirectoryBox.Text      = "UI";
            portraitDirectoryBox.Text      = "UI";

            createAutoPlayerCheck.IsChecked   = true;
            duplicateBlueprintsCheck.IsChecked = true;
            duplicateVURsCheck.IsChecked       = true;
            duplicateSingleVURCheck.IsChecked  = true;
            duplicateAudioCheck.IsChecked      = true;
            patchVoiceOverLogicCheck.IsChecked = false;
        }

        private void DisplayNameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (autoFileNameCheck.IsChecked == true)
                fileNameBox.Text = ToSafeFileName(displayNameBox.Text);
        }

        private static string ToSafeFileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var sb = new System.Text.StringBuilder();
            foreach (char c in raw)
            {
                if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
                else if (c == ' ')                       sb.Append('_');
            }
            return sb.ToString();
        }

        private void DuplicateButton_Click(object sender, RoutedEventArgs e)
        {
            if (referenceCharacterCombo.SelectedItem == null)
            {
                FrostyMessageBox.Show("Please select a reference character.", "Duplicate Character");
                return;
            }
            if (string.IsNullOrWhiteSpace(fileNameBox.Text))
            {
                FrostyMessageBox.Show("Please enter a file name for the new character.", "Duplicate Character");
                return;
            }

            ReferenceCharacter         = referenceCharacterCombo.SelectedItem?.ToString() ?? "";
            CharacterType              = characterTypeCombo.SelectedItem?.ToString() ?? "Hero";
            GameplayIdentifier         = gameplayIdentifierCombo.SelectedItem?.ToString() ?? "";
            DisplayName                = displayNameBox.Text.Trim();
            FileName                   = fileNameBox.Text.Trim();

            RootDirectory              = rootDirectoryBox.Text.Trim();
            KitDirectory               = kitDirectoryBox.Text.Trim();
            AutoplayerKitDirectory     = autoplayerKitDirectoryBox.Text.Trim();
            PrefabsDirectory           = prefabsDirectoryBox.Text.Trim();
            HealthAffectorsDirectory   = healthDirectoryBox.Text.Trim();
            VurDirectory               = vurDirectoryBox.Text.Trim();
            MetadataDirectory          = metadataDirectoryBox.Text.Trim();
            PortraitDirectory          = portraitDirectoryBox.Text.Trim();

            CreateAutoPlayerVersion    = createAutoPlayerCheck.IsChecked   == true;
            DuplicateBlueprints        = duplicateBlueprintsCheck.IsChecked == true;
            DuplicateVURs              = duplicateVURsCheck.IsChecked       == true;
            DuplicateSingleVUR         = duplicateSingleVURCheck.IsChecked  == true;
            DuplicateAudio             = duplicateAudioCheck.IsChecked      == true;
            PatchVoiceOverLogic        = patchVoiceOverLogicCheck.IsChecked == true;

            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
