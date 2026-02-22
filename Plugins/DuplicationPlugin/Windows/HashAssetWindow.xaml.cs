using Frosty.Controls;
using Frosty.Core;
using Frosty.Core.Windows;
using FrostySdk;
using FrostySdk.Attributes;
using FrostySdk.Managers;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace DuplicationPlugin.Windows
{
    /// <summary>
    /// Interaction logic for DuplicateAssetWindow.xaml
    /// </summary>
    public partial class HashAssetWindow : FrostyDockableWindow
    {
        public string Key1 { get; private set; } = "";
        public string Key2 { get; private set; } = "";

        public HashAssetWindow()
        {
            InitializeComponent();
        }

        private void AssetNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {

        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            Key1 = key1TextBox.Text;
            Key2 = key2TextBox.Text;
            DialogResult = true;
            Close();
        }

        private void FrostyDockableWindow_FrostyLoaded(object sender, EventArgs e)
        {
            
        }
    }
}
