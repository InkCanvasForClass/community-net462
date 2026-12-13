using Ink_Canvas.Helpers.CustomLinkage;
using Ink_Canvas.Properties;
using Ink_Canvas.ViewModels;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System.ComponentModel;
using System.Windows;
using Page = iNKORE.UI.WPF.Modern.Controls.Page;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class LinkageSourcesPage : Page
    {
        private bool _isLoaded;
        private PresentationLinkViewModel _presentationLink;

        public LinkageSourcesPage()
        {
            InitializeComponent();
            LinkageEndpoint.Text = $@"\\.\pipe\{CustomPresentationLinkSource.DefaultPipeName}";
            Loaded += (_, _) =>
            {
                _presentationLink = (Application.Current.MainWindow as MainWindow)?.PresentationLink;
                if (_presentationLink != null)
                    PropertyChangedEventManager.AddHandler(_presentationLink, OnConnectionChanged, nameof(PresentationLinkViewModel.IsConnected));
                LoadSettings();
            };
            Unloaded += (_, _) =>
            {
                _isLoaded = false;
                if (_presentationLink != null)
                    PropertyChangedEventManager.RemoveHandler(_presentationLink, OnConnectionChanged, nameof(PresentationLinkViewModel.IsConnected));
                _presentationLink = null;
            };
        }

        private void LoadSettings()
        {
            _isLoaded = false;
            var settings = SettingsManager.Settings.PowerPointSettings;
            CardSupportPowerPoint.IsOn = settings.PowerPointSupport;
            CardCustomLinkage.IsOn = settings.CustomLinkageEnabled;
            UpdateConnectionStatus();
            _isLoaded = true;
        }

        private void CardSupportPowerPoint_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            var settings = SettingsManager.Settings.PowerPointSettings;
            if (settings.PowerPointSupport == CardSupportPowerPoint.IsOn) return;
            settings.PowerPointSupport = CardSupportPowerPoint.IsOn;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPresentationLinkSourcesChanged();
            UpdateConnectionStatus();
        }

        private void CardCustomLinkage_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            var settings = SettingsManager.Settings.PowerPointSettings;
            if (settings.CustomLinkageEnabled == CardCustomLinkage.IsOn) return;
            settings.CustomLinkageEnabled = CardCustomLinkage.IsOn;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPresentationLinkSourcesChanged();
            UpdateConnectionStatus();
        }

        private void OnConnectionChanged(object sender, PropertyChangedEventArgs e) => UpdateConnectionStatus();

        private void UpdateConnectionStatus()
        {
            var window = Application.Current.MainWindow as MainWindow;
            if (!CardCustomLinkage.IsOn) LinkageStatus.Text = PPTStrings.CustomLinkageDisabled;
            else if (window?.IsCustomLinkageActive == true) LinkageStatus.Text = PPTStrings.CustomLinkageConnected;
            else if (window?.IsCustomLinkageConnected == true) LinkageStatus.Text = PPTStrings.CustomLinkageStandby;
            else LinkageStatus.Text = PPTStrings.CustomLinkageWaiting;
        }
    }
}
