using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Ro.Teams.LocalApi;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Lights;
using Windows.Devices.Lights.Effects;
using Windows.Foundation;
using Windows.Foundation.Collections;

using static System.Console;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Teams_Meeting_status
{
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Fsframe.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        // Power management P/Invoke declarations
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr PowerCreateRequest(ref POWER_REQUEST_CONTEXT Context);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PowerSetRequest(IntPtr PowerRequest, PowerRequestType RequestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PowerClearRequest(IntPtr PowerRequest, PowerRequestType RequestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct POWER_REQUEST_CONTEXT
        {
            public uint Version;
            public uint Flags;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string SimpleReasonString;
        }

        private enum PowerRequestType
        {
            PowerRequestDisplayRequired = 0,
            PowerRequestSystemRequired = 1,
            PowerRequestAwayModeRequired = 2
        }

        private IntPtr _powerRequest = IntPtr.Zero;

        private string _accessToken = string.Empty;
        private bool _isRunning = false;
        private System.Threading.Timer? _presenceTimer;

        private string? _lampArrayDeviceSelector;
        private Windows.Devices.Enumeration.DeviceInformationCollection? _lampArrayDevices;
        private Dictionary<string, LampArrayEffectPlaylist> _playlists = new Dictionary<string, LampArrayEffectPlaylist>();

        private string availability = "NA";
        private string target_effect = null;
        private Windows.UI.Color color = Windows.UI.Color.FromArgb(255, 255, 255, 255);
        private Windows.UI.Color _previousColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
        private string _previous_effect = null;
        private readonly object _lockObject = new object();

        Client? Teams = null;

        private float brightness = 100;


        public MainWindow()
        {
            Logger.Info("MainWindow constructor started");
            InitializeComponent();
            Get_Light();
            PrintAvailableLights();

            // Set default window size
            var appWindow = this.AppWindow;
            appWindow.Resize(new Windows.Graphics.SizeInt32 { Width = 400, Height = 300 });

            // Handle window closing to cleanup resources
            this.Closed += MainWindow_Closed;
            // Load saved token from settings

            var token = Settings.Default.Token != string.Empty ? Settings.Default.Token : null;
            if (!string.IsNullOrEmpty(token))
            {
                Logger.Info($"Loaded token from settings: {token.Substring(0, Math.Min(20, token.Length))}...");
            }
            else
            {
                Logger.Info("No saved token found");
            }

            // Initialize Teams client WITHOUT auto-connect so we can set up event handlers first
            Logger.Info("Initializing Teams client");
            Teams = new Client(autoConnect: false, token: token) ?? throw new Exception("Could not create client");

            Teams.TokenReceived += (_, args) =>
            {
                Logger.Info("Event: TokenReceived");

                // Save token to settings
                Settings.Default.Token = args.Token;
                Logger.Info($"Token saved to settings: {args.Token.Substring(0, Math.Min(20, args.Token.Length))}...");
            };

            Teams.Connected += (_, _) =>
            {
                Logger.Info("Event: Connected");
                Logger.Info($"Connection established with token: {(!string.IsNullOrEmpty(token) ? "Yes" : "No")}");
            };

            Teams.Disconnected += (_, _) => Logger.Warning("Event: Disconnected");

            Teams.PropertyChanged += (o, e) =>
            {
                if (o is null || e.PropertyName is null) return;

                var value = o.GetType()?.GetProperty(e.PropertyName)?.GetValue(o, null);
                Logger.Debug($"Event: PropertyChanged: {e.PropertyName}={value}");
                if (e.PropertyName == "IsInMeeting" )
                {
                    Logger.Info($"IsInMeeting changed to: {value}");
                    if (value is bool isInMeeting && isInMeeting)
                    {
                        availability = "Busy";
                    }
                    else
                    {
                        availability = "Available";
                        
                    }
                    if (_isRunning)
                    {
                        switch (availability)
                        {
                            case "Busy":
                                Logger.Info("Setting light to Red (Busy)");
                                SetLampArrayColor(Windows.UI.Color.FromArgb(255, 255, 0, 0));
                                break;
                            case "Available":
                                Logger.Info("Setting light to Green (Available)");
                                SetLampArrayColor(Windows.UI.Color.FromArgb(255, 0, 255, 0));
                                break;

                        }
                    }
                    StatusTextBlock.Text = $"Team Status: {availability}";
                }
            };

            Teams.ErrorReceived += (_, args) => Logger.Error($"Event: ErrorReceived: {args.ErrorMessage}");
            Connect_Teams_API();


            availability = Teams.IsInMeeting ? "Busy" : "Available";
            StatusTextBlock.Text = $"Team Status: {availability}";
            Logger.Info($"Initial status: {availability}");
        }

        private async void Connect_Teams_API()
        {
            try
            {
                if (Teams == null)
                {
                    Logger.Error("Teams client not initialized");
                    return;
                }
                Logger.Info("Connecting to Teams Local API...");
                // Now connect with the token
                await Teams.Connect(true, CancellationToken.None);
                Logger.Info("Connected to Teams Local API successfully");
            }
            catch (Exception ex)
            {
                Logger.Error($"Error connecting to Teams Local API: {ex.Message}", ex);
            }
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            Logger.Info("Window closing - cleaning up resources");

            _isRunning = false;

            AllowSystemSleep();
            ReleaseLampArrays();
            Logger.Info("=== Application Closed ===");
        }

        private async void Get_Light()
        {
            Logger.Info("Searching for lamp array devices...");
            _lampArrayDeviceSelector = LampArray.GetDeviceSelector();
            _lampArrayDevices = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(_lampArrayDeviceSelector);
        }

        private async void PrintAvailableLights()
        {
            await System.Threading.Tasks.Task.Delay(1000);

            if (_lampArrayDevices != null && _lampArrayDevices.Count > 0)
            {
                Logger.Info($"Found {_lampArrayDevices.Count} lamp array device(s):");
                foreach (var device in _lampArrayDevices)
                {
                    Logger.Info($"  - {device.Name} (ID: {device.Id})");
                }
            }
            else
            {
                Logger.Warning("No lamp array devices found");
            }
        }

        private async void SetLampArrayBrightness(float brightness)
        {
            if (_lampArrayDevices != null && _lampArrayDevices.Count > 0)
            {
                foreach (var deviceInfo in _lampArrayDevices)
                {
                    var lampArray = await LampArray.FromIdAsync(deviceInfo.Id);
                    if (lampArray != null)
                    {
                        lampArray.BrightnessLevel = brightness/100;
                        Logger.Debug($"Set brightness of {deviceInfo.Name} to {brightness}%");
                    }
                }
            }
            else
            {
                Logger.Warning("No lamp array devices found to set brightness");
            }
        }

        private async void SetLampArrayColor(Windows.UI.Color targetColor, string target_effect = null)
        {
            if (targetColor == _previousColor && target_effect == _previous_effect)
            {
                return;
            }
            _previousColor = targetColor;
            _previous_effect = target_effect;
            Logger.Debug($"Setting lamp array color: R={targetColor.R}, G={targetColor.G}, B={targetColor.B}, Effect={target_effect ?? "solid"}");
            
            if (_lampArrayDevices != null && _lampArrayDevices.Count > 0)
            {

                foreach (var deviceInfo in _lampArrayDevices)
                {
                    var lampArray = await LampArray.FromIdAsync(deviceInfo.Id);
                    if (lampArray != null)
                    {
                        if (_playlists.ContainsKey(deviceInfo.Id))
                        {
                            _playlists[deviceInfo.Id].Stop();
                            _playlists[deviceInfo.Id] = new LampArrayEffectPlaylist();
                            _playlists[deviceInfo.Id].RepetitionMode = LampArrayRepetitionMode.Forever;
                        }
                        else
                        {
                            _playlists[deviceInfo.Id] = new LampArrayEffectPlaylist();
                            _playlists[deviceInfo.Id].RepetitionMode = LampArrayRepetitionMode.Forever;
                        }

                        int[] indices = Enumerable.Range(0, lampArray.LampCount).ToArray();
                        if (target_effect == null)
                        {
                            var effect = new LampArraySolidEffect(lampArray, indices)
                            {
                                Color = targetColor,
                                CompletionBehavior = LampArrayEffectCompletionBehavior.KeepState,
                            };
                            _playlists[deviceInfo.Id].Append(effect);
                        }
                        else if (target_effect == "pulse")
                        {
                            var effect = new LampArrayBlinkEffect(lampArray, indices)
                            {
                                Color = targetColor,
                                AttackDuration = TimeSpan.FromMilliseconds(500),
                                DecayDuration = TimeSpan.FromMilliseconds(500),
                                SustainDuration = TimeSpan.FromMilliseconds(1000),
                                RepetitionMode = LampArrayRepetitionMode.Forever,

                            };
                            _playlists[deviceInfo.Id].Append(effect);

                        }
                        else
                        {
                            var effect = new LampArraySolidEffect(lampArray, indices)
                            {
                                Color = targetColor,
                                CompletionBehavior = LampArrayEffectCompletionBehavior.KeepState
                            };
                            _playlists[deviceInfo.Id].Append(effect);
                        }

                        _playlists[deviceInfo.Id].Start();
                        Logger.Debug($"Applied effect to {deviceInfo.Name}");
                    }
                }
            }
            else
            {
                Logger.Warning("No lamp array devices found");
            }
        }

        private void ReleaseLampArrays()
        {
            Logger.Info("Releasing lamp arrays");
            foreach (var playlist in _playlists.Values)
            {
                playlist.Stop();
            }
            _playlists.Clear();
            _previousColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
            _previous_effect = null;
        }

        private void PreventSystemSleep()
        {
            try
            {
                if (_powerRequest == IntPtr.Zero)
                {
                    var context = new POWER_REQUEST_CONTEXT
                    {
                        Version = 0,
                        Flags = 0x00000001,
                        SimpleReasonString = "Teams Presence Dynamic Light is monitoring presence status"
                    };

                    _powerRequest = PowerCreateRequest(ref context);

                    if (_powerRequest != IntPtr.Zero)
                    {
                        PowerSetRequest(_powerRequest, PowerRequestType.PowerRequestSystemRequired);
                        Logger.Info("Power request created - system will stay awake");
                    }
                    else
                    {
                        Logger.Error("Failed to create power request");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Error preventing system sleep", ex);
            }
        }

        private void AllowSystemSleep()
        {
            try
            {
                if (_powerRequest != IntPtr.Zero)
                {
                    PowerClearRequest(_powerRequest, PowerRequestType.PowerRequestSystemRequired);
                    CloseHandle(_powerRequest);
                    _powerRequest = IntPtr.Zero;
                    Logger.Info("Power request cleared - system can sleep");
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Error allowing system sleep", ex);
            }
        }

        private async void Toggle_Change(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton toggleButton && toggleButton.IsChecked == true)
            {
                Logger.Info("Toggle is ON - Starting presence monitoring");
                _isRunning = true;

                PreventSystemSleep();

                StatusTextBlock.Text = $"Team Status: {availability}";

                switch (availability)
                {
                    case "Busy":
                        SetLampArrayColor(Windows.UI.Color.FromArgb(255, 255, 0, 0));
                        break;
                    case "Available":
                        SetLampArrayColor(Windows.UI.Color.FromArgb(255, 0, 255, 0));
                        break;

                }

                SetLampArrayBrightness(brightness);

            }
            else
            {
                Logger.Info("Toggle is OFF - Stopping presence monitoring");
                _isRunning = false;

                AllowSystemSleep();
                ReleaseLampArrays();
            }
        }

        private void Connect_API(object sender, RoutedEventArgs e)
        {
            Logger.Info("Manual API connection requested");
            Connect_Teams_API();
        }

        private void Mute_button(object sender, RoutedEventArgs e)
        {
            if (Teams != null)
            {
                var newMuteState = !Teams.IsMuted;
                Teams.IsMuted = newMuteState;
                Logger.Info($"Mute toggled to: {newMuteState}");
            }
        }

        private void Brightness_Adjust(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (sender is Slider slider)
            {
                brightness = (float)slider.Value;
                if (_isRunning)
                {
                    SetLampArrayBrightness(brightness);
                }
                Logger.Debug($"Brightness adjusted to: {brightness}%");
            }
        }

        private void OpenLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var logDirectory = Logger.GetLogDirectory();
                Logger.Info($"Opening log directory: {logDirectory}");
                
                // Open the log directory in Windows Explorer
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = logDirectory,
                    UseShellExecute = true,
                    Verb = "open"
                });
            }
            catch (Exception ex)
            {
                Logger.Error("Error opening log directory", ex);
            }
        }
    }

    public static class DispatcherQueueExtensions
    {
        public static Task EnqueueAsync(this DispatcherQueue dispatcher, Action action)
        {
            var tcs = new TaskCompletionSource<bool>();

            dispatcher.TryEnqueue(() =>
            {
                try
                {
                    action();
                    tcs.SetResult(true);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });

            return tcs.Task;
        }
    }
}