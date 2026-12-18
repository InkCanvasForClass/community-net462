using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Windows;
using System.Windows.Controls;
using Page = iNKORE.UI.WPF.Modern.Controls.Page;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class PPTSyncPage : Page
    {
        private bool _isLoaded = false;

        public PPTSyncPage()
        {
            InitializeComponent();
            Loaded += PPTSyncPage_Loaded;
            Unloaded += PPTSyncPage_Unloaded;
        }

        private void PPTSyncPage_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSettings();
            _isLoaded = true;
        }

        private void PPTSyncPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;
        }

        private void LoadSettings()
        {
            _isLoaded = false;
            var ppt = SettingsManager.Settings.PowerPointSettings;

            ComboBoxPPTArchitecture.SelectedIndex = (int)ppt.PPTLinkMode;
            CardPowerPointEnhancement.IsOn = ppt.EnablePowerPointEnhancement;
            CardSkipAnimationsWhenGoNext.IsOn = ppt.SkipAnimationsWhenGoNext;
            CardSupportWPS.IsOn = ppt.IsSupportWPS;
            CardEnableWppProcessKill.IsOn = ppt.EnableWppProcessKill;
            UpdatePPTArchitectureDependentCards();

            CardShowCanvasAtNewSlideShow.IsOn = ppt.IsShowCanvasAtNewSlideShow;
            CardEnableSmartMode.IsOn = ppt.EnableSmartMode;

            CardEnableTwoFingerGestureInPresentationMode.IsOn = ppt.IsEnableTwoFingerGestureInPresentationMode;
            CardEnableFingerGestureSlideShowControl.IsOn = ppt.IsEnableFingerGestureSlideShowControl;
            CardEnablePPTTimeCapsule.IsOn = ppt.EnablePPTTimeCapsule;
            ComboBoxPPTTimeCapsulePosition.SelectedIndex = ppt.PPTTimeCapsulePosition;
            CardShowPPTSidebarByDefault.IsOn = ppt.ShowPPTSidebarByDefault;
            CardShowPPTModePrompt.IsOn = ppt.ShowPPTModePrompt;

            CardAutoSaveScreenShotInPowerPoint.IsOn = ppt.IsAutoSaveScreenShotInPowerPoint;
            CardAutoSaveStrokesInPowerPoint.IsOn = ppt.IsAutoSaveStrokesInPowerPoint;

            CardNotifyPreviousPage.IsOn = ppt.IsNotifyPreviousPage;
            CardAlwaysGoToFirstPageOnReenter.IsOn = ppt.IsAlwaysGoToFirstPageOnReenter;
            CardNotifyHiddenPage.IsOn = ppt.IsNotifyHiddenPage;
            CardNotifyAutoPlayPresentation.IsOn = ppt.IsNotifyAutoPlayPresentation;

            _isLoaded = true;
        }

        #region PPT Basic

        private void UpdatePPTArchitectureDependentCards()
        {
            var mode = SettingsManager.Settings.PowerPointSettings.PPTLinkMode;
            CardPPTArchitecture.Description = mode == PPTLinkMode.Agent
                ? Properties.PPTStrings.PPTAgentArchitectureHint : null;
            bool isComArchitecture = mode == PPTLinkMode.Com;
            var visibility = isComArchitecture ? Visibility.Visible : Visibility.Collapsed;
            CardPowerPointEnhancement.Visibility = visibility;
            CardSupportWPS.Visibility = visibility;
            CardEnableWppProcessKill.Visibility = visibility;
        }

        private void ToggleSwitchPowerPointEnhancement_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            var ppt = SettingsManager.Settings.PowerPointSettings;
            if (ppt.EnablePowerPointEnhancement == CardPowerPointEnhancement.IsOn) return;
            ppt.EnablePowerPointEnhancement = CardPowerPointEnhancement.IsOn;
            if (ppt.EnablePowerPointEnhancement)
            {
                ppt.IsSupportWPS = false;
                _isLoaded = false;
                CardSupportWPS.IsOn = false;
                _isLoaded = true;
            }
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPresentationLinkSourcesChanged();
        }

        private void ComboBoxPPTArchitecture_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || ComboBoxPPTArchitecture.SelectedIndex < 0) return;
            var ppt = SettingsManager.Settings.PowerPointSettings;
            var selectedMode = (PPTLinkMode)ComboBoxPPTArchitecture.SelectedIndex;
            if (ppt.PPTLinkMode == selectedMode) return;

            ppt.PPTLinkMode = selectedMode;
            if (ppt.PPTLinkMode != PPTLinkMode.Com)
            {
                ppt.EnablePowerPointEnhancement = false;
                ppt.IsSupportWPS = false;
                _isLoaded = false;
                CardPowerPointEnhancement.IsOn = false;
                CardSupportWPS.IsOn = false;
                _isLoaded = true;
            }
            UpdatePPTArchitectureDependentCards();
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPresentationLinkSourcesChanged();
        }

        private void ToggleSwitchSkipAnimationsWhenGoNext_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            var ppt = SettingsManager.Settings.PowerPointSettings;
            if (ppt.SkipAnimationsWhenGoNext == CardSkipAnimationsWhenGoNext.IsOn) return;
            ppt.SkipAnimationsWhenGoNext = CardSkipAnimationsWhenGoNext.IsOn;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPresentationLinkSourcesChanged();
        }

        private void ToggleSwitchSupportWPS_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            var ppt = SettingsManager.Settings.PowerPointSettings;
            if (ppt.IsSupportWPS == CardSupportWPS.IsOn) return;
            ppt.IsSupportWPS = CardSupportWPS.IsOn;
            if (ppt.IsSupportWPS)
            {
                if (ppt.EnablePowerPointEnhancement)
                {
                    ppt.EnablePowerPointEnhancement = false;
                    _isLoaded = false;
                    CardPowerPointEnhancement.IsOn = false;
                    _isLoaded = true;
                }
            }
            SettingsActionHub.OnSupportWPSChanged();
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchEnableWppProcessKill_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.EnableWppProcessKill = CardEnableWppProcessKill.IsOn;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPresentationLinkSourcesChanged();
        }

        #endregion

        #region PPT SlideShow Entry & Gesture

        private void ToggleSwitchEnableSmartMode_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.EnableSmartMode = CardEnableSmartMode.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchShowCanvasAtNewSlideShow_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsShowCanvasAtNewSlideShow = CardShowCanvasAtNewSlideShow.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchEnableTwoFingerGestureInPresentationMode_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsEnableTwoFingerGestureInPresentationMode = CardEnableTwoFingerGestureInPresentationMode.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchEnableFingerGestureSlideShowControl_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsEnableFingerGestureSlideShowControl = CardEnableFingerGestureSlideShowControl.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchEnablePPTTimeCapsule_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.EnablePPTTimeCapsule = CardEnablePPTTimeCapsule.IsOn;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPPTTimeCapsuleChanged();
        }

        private void ComboBoxPPTTimeCapsulePosition_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || ComboBoxPPTTimeCapsulePosition == null) return;
            SettingsManager.Settings.PowerPointSettings.PPTTimeCapsulePosition = ComboBoxPPTTimeCapsulePosition.SelectedIndex;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPPTTimeCapsulePositionChanged();
        }

        private void SliderPPTTimeCapsuleOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_isLoaded || SliderPPTTimeCapsuleOpacity == null) return;
            var val = Math.Round(SliderPPTTimeCapsuleOpacity.Value, 2);
            if (SliderPPTTimeCapsuleOpacity.Value != val)
            {
                SliderPPTTimeCapsuleOpacity.Value = val;
                return;
            }
            SettingsManager.Settings.PowerPointSettings.PPTTimeCapsuleOpacity = val;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPPTTimeCapsuleOpacityChanged();
        }

        private void SliderPPTTimeCapsuleScale_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_isLoaded || SliderPPTTimeCapsuleScale == null) return;
            var val = Math.Round(SliderPPTTimeCapsuleScale.Value, 1);
            if (SliderPPTTimeCapsuleScale.Value != val)
            {
                SliderPPTTimeCapsuleScale.Value = val;
                return;
            }
            SettingsManager.Settings.PowerPointSettings.PPTTimeCapsuleScale = val;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnPPTTimeCapsuleScaleChanged();
        }

        private void ButtonResetPPTTimeCapsulePosition_Click(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsActionHub.OnResetPPTTimeCapsulePosition();
        }

        #endregion

        #region PPT Auto Save & Notifications

        private void ToggleSwitchShowPPTSidebarByDefault_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.ShowPPTSidebarByDefault = CardShowPPTSidebarByDefault.IsOn;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnShowPPTSidebarByDefaultChanged();
        }

        private void ToggleSwitchShowPPTModePrompt_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.ShowPPTModePrompt = CardShowPPTModePrompt.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchAutoSaveScreenShotInPowerPoint_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsAutoSaveScreenShotInPowerPoint = CardAutoSaveScreenShotInPowerPoint.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchAutoSaveStrokesInPowerPoint_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint = CardAutoSaveStrokesInPowerPoint.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchNotifyPreviousPage_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsNotifyPreviousPage = CardNotifyPreviousPage.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchAlwaysGoToFirstPageOnReenter_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsAlwaysGoToFirstPageOnReenter = CardAlwaysGoToFirstPageOnReenter.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchNotifyHiddenPage_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsNotifyHiddenPage = CardNotifyHiddenPage.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchNotifyAutoPlayPresentation_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.PowerPointSettings.IsNotifyAutoPlayPresentation = CardNotifyAutoPlayPresentation.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        #endregion
    }
}
