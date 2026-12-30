// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HopCast
{
    // The second device in Split View: its own receiver ("<name> 2"), its own copy of the engine (hc_engine2.dll),
    // its own frame. It shows picture and sound; recording and clips stay with the first device.
    internal sealed class SecondPhone
    {
        public const int Port = 5556;
        private static readonly Regex RequestRx = new Regex(@"connection request from (.+) \(([A-Za-z]+\d+,\d+)\) with deviceID");
        private static readonly Regex LocalRx = new Regex(@"^\s*Local\s*:\s*([0-9.]+)");
        private static readonly Regex PinRx = new Regex(@"HOPCAST_PIN\s+(\d{4})");

        private readonly Dispatcher _ui;
        private readonly AppSettings _settings;
        private readonly PhoneFrame _frame;
        private readonly TextBlock _text;
        private readonly Shape _dot;
        private readonly Action<string> _toast;
        private readonly Action<string> _showPin;
        private readonly Action _hidePin;
        private readonly D3DImage _d3d = new D3DImage();
        private Native.StateFn _onState;
        private Native.SizeFn _onSize;
        private Native.FrameFn _onFrame;
        private HostProcess _host;
        private DispatcherTimer _after;
        private bool _engineStarted, _engineOk, _closing, _muted = true, _wasConnected, _blinking, _bezel = true;
        private int _pending, _transition, _restarts, _w = 996, _h = 2160, _newW = 996, _newH = 2160;
        private UiState _state = UiState.Starting;
        private string _model = "", _link = "Network";
        private double _fps;

        public SecondPhone(Dispatcher ui, AppSettings settings, PhoneFrame frame, TextBlock text, Shape dot,
                           Action<string> toast, Action<string> showPin, Action hidePin)
        {
            _ui = ui;
            _settings = settings;
            _frame = frame;
            _text = text;
            _dot = dot;
            _toast = toast;
            _showPin = showPin;
            _hidePin = hidePin;
            _after = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _after.Tick += (s, a) => { _after.Stop(); if (_state == UiState.Disconnected) Show(UiState.Waiting, ""); };
        }

        public bool Muted { get { return _muted; } }
        public int W { get { return _w; } }
        public int H { get { return _h; } }
        public Action LayoutChanged;   // the main window re-fits both devices when this one changes shape
        public string Kind { get { return _model.StartsWith("iPad") ? "iPad" : "iPhone"; } }
        public bool IsActive
        {
            get { return _state == UiState.Detected || _state == UiState.Connecting || _state == UiState.Connected || _state == UiState.Interrupted; }
        }

        // ---------------------------------------------------------------- start and stop
        public void StartReceiver()
        {
            if (_closing) return;
            if (!_engineStarted) StartEngine();
            if (!_engineOk) return;
            StopHostOnly();
            _host = new HostProcess();
            _host.Line += OnHostLine;
            _host.Exited += OnHostExited;
            if (_host.Start(System.IO.Path.Combine(AppContext.BaseDirectory, "uxplay.exe"), _settings.HostArguments(Port, 2)))
                Show(UiState.Waiting, "");
            else
                Show(UiState.Error, "Cannot start the second receiver: " + _host.LastError);
        }

        private void StartEngine()
        {
            _engineStarted = true;
            _frame.PreviewImage.Source = _d3d;
            _d3d.IsFrontBufferAvailableChanged += (s, a) => { if (_d3d.IsFrontBufferAvailable) SetBackBuffer(); };
            _frame.ApplyShape(_w, _h, _bezel, _settings.AutoRotate);
            var cfg = new HcConfig { Port = Port, Audio = 1, VideoDelayMs = _settings.LowLatency ? 0 : 40, AudioPrebufferMs = 40, PhoneVolume = 1 };
            _onState = OnState;
            _onSize = OnSize;
            _onFrame = OnFrame;
            try
            {
                _engineOk = Native2.hc_start(ref cfg, _onState, _onSize, _onFrame) != 0;
                if (!_engineOk) { Show(UiState.Error, Native.Str(Native2.hc_last_error())); return; }
                SetBackBuffer();
                Native2.hc_set_audio(0);   // the second device starts silent; unmute it with its speaker button
                Native2.hc_set_audio_device(_settings.AudioDeviceId ?? "");
            }
            catch (DllNotFoundException) { _engineOk = false; Show(UiState.Error, "hc_engine2.dll is missing. Run build_all.sh again."); }
            catch (EntryPointNotFoundException) { _engineOk = false; Show(UiState.Error, "The engine files are older than the app. Run build_all.sh again."); }
            catch (Exception ex) { _engineOk = false; Crash.Log(ex, "second engine"); Show(UiState.Error, ex.Message); }
        }

        private void StopHostOnly()
        {
            if (_host != null) { _host.Stop(); _host = null; }
        }

        // Split View switched off: stop listening for a second device (the engine stays idle, ready for next time).
        public void StopReceiver()
        {
            _hidePin();
            _wasConnected = false;
            StopHostOnly();
            Show(UiState.Starting, "");
        }

        public void Shutdown()
        {
            _closing = true;
            StopHostOnly();
            if (_engineOk)
            {
                try { Native2.hc_stop(); } catch (Exception ex) { Crash.Log(ex, "second engine stop"); }
            }
        }

        public void Disconnect()
        {
            if (_closing || !_engineOk) return;
            _wasConnected = false;
            StartReceiver();   // a new receiver replaces the old one; the device's mirroring ends
            Show(UiState.Disconnected, "");
            _after.Stop();
            _after.Start();
        }

        public bool ToggleMute()
        {
            _muted = !_muted;
            try { Native2.hc_set_audio(_muted ? 0 : 1); } catch (Exception ex) { Crash.Log(ex, "second device sound"); }
            return _muted;
        }

        public void SetBezel(bool bezel)
        {
            _bezel = bezel;
            _frame.ApplyShape(_w, _h, _bezel, _settings.AutoRotate);
            if (LayoutChanged != null) LayoutChanged();
        }

        // ---------------------------------------------------------------- the picture
        private void SetBackBuffer()
        {
            IntPtr surface = Native2.hc_surface();
            if (surface == IntPtr.Zero) return;
            _d3d.Lock();
            _d3d.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface);
            _d3d.Unlock();
        }

        private void OnFrame()
        {
            if (_closing) return;
            if (System.Threading.Interlocked.Exchange(ref _pending, 1) == 0)
                _ui.BeginInvoke(DispatcherPriority.Render, new Action(ApplyFrame));
        }

        private void ApplyFrame()
        {
            System.Threading.Interlocked.Exchange(ref _pending, 0);
            if (_closing || !_d3d.IsFrontBufferAvailable || _d3d.PixelWidth == 0) return;
            _d3d.Lock();
            _d3d.AddDirtyRect(new Int32Rect(0, 0, _d3d.PixelWidth, _d3d.PixelHeight));
            _d3d.Unlock();
        }

        private void OnSize(int w, int h)
        {
            if (_closing) return;
            _newW = w;
            _newH = h;
            _ui.BeginInvoke(new Action(Transition));
        }

        private void Transition()
        {
            if (_closing) return;
            int id = ++_transition;
            UIElement target = _frame.FadeTarget;
            var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            fadeOut.Completed += (s, a) =>
            {
                if (id != _transition || _closing) return;
                _w = _newW;
                _h = _newH;
                _frame.ApplyShape(_w, _h, _bezel, _settings.AutoRotate);
                if (LayoutChanged != null) LayoutChanged();
                SetBackBuffer();
                target.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            };
            target.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }

        // ---------------------------------------------------------------- states
        private void OnState(int state, int w, int h)
        {
            if (_closing) return;
            _ui.BeginInvoke(new Action(() => HandleState(state)));
        }

        private void HandleState(int state)
        {
            if (_closing) return;
            switch (state)
            {
                case Native.Waiting:
                    if (_wasConnected)
                    {
                        _wasConnected = false;
                        Show(UiState.Disconnected, "");
                        _after.Stop();
                        _after.Start();
                    }
                    else if (_state != UiState.Error && _state != UiState.Disconnected)
                    {
                        Show(UiState.Waiting, "");
                    }
                    break;
                case Native.Connected: _hidePin(); Show(UiState.Connecting, ""); break;
                case Native.Streaming: _hidePin(); _wasConnected = true; Show(UiState.Connected, ""); break;
                case Native.Stalled: Show(UiState.Interrupted, ""); break;
                case Native.Error: Show(UiState.Error, Native.Str(Native2.hc_last_error())); break;
            }
        }

        private void OnHostLine(string line)
        {
            if (_closing) return;
            _ui.BeginInvoke(new Action(() => HandleHostLine(line)));
        }

        private void HandleHostLine(string line)
        {
            if (_closing) return;
            Match pin = PinRx.Match(line);
            if (pin.Success) { _showPin(pin.Groups[1].Value); return; }
            Match loc = LocalRx.Match(line);
            if (loc.Success) { _link = NetworkInfo.Describe(loc.Groups[1].Value); return; }
            if (line.Contains("Accepted IPv4 client"))
            {
                if (_state != UiState.Connected && _state != UiState.Interrupted) Show(UiState.Detected, "");
            }
            else if (line.StartsWith("connection request from"))
            {
                Match m = RequestRx.Match(line);
                if (m.Success) _model = m.Groups[2].Value;
                if (_state != UiState.Connected && _state != UiState.Interrupted) Show(UiState.Connecting, "");
            }
            else if (line.Contains("raop_rtp_mirror starting mirroring"))
            {
                _hidePin();
            }
        }

        private void OnHostExited()
        {
            if (_closing) return;
            _ui.BeginInvoke(new Action(() =>
            {
                if (_closing) return;
                if (_restarts < 5) { _restarts++; StartReceiver(); }
                else Show(UiState.Error, "The second receiver keeps stopping.");
            }));
        }

        private string Friendly()
        {
            return HistoryStore.FriendlyModel(_model);
        }

        private void Show(UiState s, string detail)
        {
            _state = s;
            bool live = s == UiState.Connected || s == UiState.Interrupted;
            string text, color, idle;
            bool blink = false;
            switch (s)
            {
                case UiState.Waiting:
                    text = "Waiting for \u201C" + _settings.DeviceName + " 2\u201D"; color = "#7B8094"; blink = true; idle = "Waiting for the second device"; break;
                case UiState.Detected:
                    text = "Device detected"; color = "#F2C14E"; blink = true; idle = "Device detected"; break;
                case UiState.Connecting:
                    text = "Connecting" + (_model.Length > 0 ? " " + Friendly() : "") + "..."; color = "#F2C14E"; blink = true; idle = "Connecting..."; break;
                case UiState.Connected:
                    text = Kind + " connected \u2022 " + _link + (_fps >= 1 ? " \u2022 " + _fps.ToString("F0") + " FPS" : "");
                    color = "#49BB65"; idle = ""; break;
                case UiState.Interrupted:
                    text = "Connection interrupted"; color = "#F08A4B"; blink = true; idle = ""; break;
                case UiState.Disconnected:
                    text = "Disconnected"; color = "#7B8094"; idle = "Disconnected"; break;
                case UiState.Error:
                    text = "Problem: " + detail; color = "#E5534B"; idle = "Something went wrong"; break;
                default:
                    text = "Second device"; color = "#7B8094"; idle = "Second device"; break;
            }
            _text.Text = text;
            _dot.Fill = (Brush)new BrushConverter().ConvertFromString(color);
            SetBlink(blink);
            _frame.SetIdle(!live, idle);
        }

        private void SetBlink(bool blink)
        {
            if (blink == _blinking) return;
            _blinking = blink;
            _dot.BeginAnimation(UIElement.OpacityProperty, null);
            if (blink)
                _dot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, 0.2, TimeSpan.FromMilliseconds(800))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            else
                _dot.Opacity = 1;
        }

        // Called from the main window's timer: keeps the status line current.
        public void Tick()
        {
            if (!_engineOk || _closing) return;
            try
            {
                HcStats st;
                Native2.hc_get_stats(out st);
                _fps = st.Fps;
                if (st.Width > 0) { _w = st.Width; _h = st.Height; }
                if (_state == UiState.Connected)
                    _text.Text = Kind + " connected \u2022 " + _link + (_fps >= 1 ? " \u2022 " + _fps.ToString("F0") + " FPS" : "");
            }
            catch (Exception) { }
        }
    }
}
