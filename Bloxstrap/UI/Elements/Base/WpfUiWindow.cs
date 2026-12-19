using System.Windows;
using System.Windows.Interop;
using System.Windows.Navigation;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Mvvm.Contracts;
using Wpf.Ui.Mvvm.Services;

namespace Bloxstrap.UI.Elements.Base
{
    public abstract class WpfUiWindow : UiWindow
    {
        private static bool _backdropBroken;
        private readonly IThemeService _themeService = new ThemeService();

        public WpfUiWindow()
        {
            ApplyTheme();
        }

        public void ApplyTheme()
        {
            const int customThemeIndex = 2; // index for CustomTheme merged dictionary

            var appTheme = App.Settings.Prop.Theme.GetFinal() == Enums.Theme.Dark ? ThemeType.Dark : ThemeType.Light;
            if (_backdropBroken)
                Wpf.Ui.Appearance.Theme.Apply(appTheme, BackgroundType.Disable);
            else
                _themeService.SetTheme(appTheme);
            _themeService.SetSystemAccent();

            // there doesn't seem to be a way to query the name for merged dictionaries
            var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/UI/Style/{Enum.GetName(App.Settings.Prop.Theme.GetFinal())}.xaml") };
            Application.Current.Resources.MergedDictionaries[customThemeIndex] = dict;

#if QA_BUILD
            this.BorderBrush = System.Windows.Media.Brushes.Red;
            this.BorderThickness = new Thickness(4);
#endif
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            if (App.Settings.Prop.WPFSoftwareRender || App.LaunchSettings.NoGPUFlag.Active)
            {
                if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
                    hwndSource.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            }

            var backdropType = WindowBackdropType;
            bool shouldGuard = backdropType != BackgroundType.None && backdropType != BackgroundType.Disable;

            // Prevent UiWindow from scheduling its unguarded Loaded-handler backdrop apply (#6771).
            if (shouldGuard)
                WindowBackdropType = BackgroundType.Disable;

            base.OnSourceInitialized(e);

            if (!shouldGuard)
                return;

            if (_backdropBroken)
                return;

            // Restore intended type; our OnBackdropTypeChanged defers to a guarded Loaded apply.
            WindowBackdropType = backdropType;
        }

        protected override void OnBackdropTypeChanged(BackgroundType oldValue, BackgroundType newValue)
        {
            if (newValue == BackgroundType.None || newValue == BackgroundType.Disable)
            {
                Loaded -= ApplyBackdropOnLoaded;
                try { Wpf.Ui.Appearance.Background.Remove(this); }
                catch (Exception ex) { App.Logger.WriteException("WpfUiWindow::OnBackdropTypeChanged", ex); }
                return;
            }

            if (_backdropBroken)
            {
                // Avoid Wpf.Ui scheduling its unguarded Loaded-handler apply.
                if (WindowBackdropType != BackgroundType.Disable)
                    WindowBackdropType = BackgroundType.Disable;
                return;
            }

            if (!IsLoaded)
            {
                // Defer to Loaded and apply guardedly ourselves. Calling base would schedule
                // Wpf.Ui's unguarded Loaded handler which crashes on affected machines (#6771).
                Loaded -= ApplyBackdropOnLoaded;
                Loaded += ApplyBackdropOnLoaded;
                return;
            }

            try
            {
                ApplyBackdropGuarded();
            }
            catch (Exception ex) when (IsBackdropUnsupported(ex))
            {
                DisableBackdropForProcess(ex);
            }
        }

        private void ApplyBackdropOnLoaded(object sender, RoutedEventArgs _)
        {
            Loaded -= ApplyBackdropOnLoaded;

            if (WindowBackdropType == BackgroundType.None || WindowBackdropType == BackgroundType.Disable)
                return;

            if (_backdropBroken)
            {
                WindowBackdropType = BackgroundType.Disable;
                return;
            }

            try
            {
                ApplyBackdropGuarded();
            }
            catch (Exception ex) when (IsBackdropUnsupported(ex))
            {
                DisableBackdropForProcess(ex);
            }
        }

        private void ApplyBackdropGuarded()
        {
            // Mirrors UiWindow/Background.Apply(Window,type): only valid when loaded/handle exists.
            // Window.Background (Brush) hides the Wpf.Ui type name here, so qualify it.
            Wpf.Ui.Appearance.Background.Apply(this, WindowBackdropType);
        }

        private void DisableBackdropForProcess(Exception ex)
        {
            if (_backdropBroken)
                return;

            _backdropBroken = true;
            App.Logger.WriteException("WpfUiWindow::DisableBackdropForProcess", ex);

            // Future windows: ThemeService/Background.UpdateAll must not re-apply the broken backdrop.
            try { Wpf.Ui.Appearance.Theme.Apply(Wpf.Ui.Appearance.Theme.GetAppTheme(), BackgroundType.Disable); }
            catch (Exception themeEx) { App.Logger.WriteException("WpfUiWindow::DisableBackdropForProcess", themeEx); }

            WindowBackdropType = BackgroundType.Disable;
        }

        internal static bool TryHandleBackdropException(Exception ex)
        {
            // Only claim exceptions from Wpf.Ui's backdrop code, so unrelated
            // NotImplementedExceptions still go through normal error handling.
            if (!IsBackdropUnsupported(ex) || !IsBackdropFailure(ex))
                return false;

            _backdropBroken = true;
            App.Logger.WriteException("WpfUiWindow::TryHandleBackdropException", ex);

            // Stop Theme.UpdateBackground from re-applying the broken backdrop to other windows.
            try { Wpf.Ui.Appearance.Theme.Apply(Wpf.Ui.Appearance.Theme.GetAppTheme(), BackgroundType.Disable); }
            catch (Exception themeEx) { App.Logger.WriteException("WpfUiWindow::TryHandleBackdropException", themeEx); }

            return true;
        }

        private static bool IsBackdropUnsupported(Exception ex)
        {
            Exception? current = ex;
            while (current is not null)
            {
                if (current is NotImplementedException
                    || (current is System.Runtime.InteropServices.COMException com && com.HResult == unchecked((int)0x80004001)))
                    return true;

                current = current.InnerException;
            }

            return false;
        }

        private static bool IsBackdropFailure(Exception ex)
        {
            Exception? current = ex;
            while (current is not null)
            {
                string? stack = current.StackTrace;
                if (stack is not null
                    && (stack.Contains("Wpf.Ui.Interop.UxTheme.SetWindowThemeAttribute", StringComparison.Ordinal)
                        || stack.Contains("Wpf.Ui.Interop.UnsafeNativeMethods.RemoveWindowCaption", StringComparison.Ordinal)
                        || stack.Contains("Wpf.Ui.Appearance.Background.Apply", StringComparison.Ordinal)))
                    return true;

                current = current.InnerException;
            }

            return false;
        }

        protected void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            Utilities.ShellExecute(e.Uri.AbsoluteUri);
        }
    }
}
