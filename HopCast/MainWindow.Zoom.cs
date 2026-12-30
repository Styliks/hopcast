// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace HopCast
{
    // The magnifier (Developer mode): in full screen the picture can be enlarged beyond the screen edges and moved around.
    public partial class MainWindow
    {
        private double _zoom = 1, _panX, _panY, _panStartX, _panStartY;
        private Point _dragStart;
        private bool _panning;

        private void InitZoom()
        {
            var group = new TransformGroup();
            group.Children.Add(new ScaleTransform(1, 1));
            group.Children.Add(new TranslateTransform(0, 0));
            PhoneHostFull.RenderTransformOrigin = new Point(0.5, 0.5);
            PhoneHostFull.RenderTransform = group;
        }

        private bool ZoomAllowed()
        {
            return _full && _settings.DeveloperMode && _settings.DevZoom;
        }

        private void ApplyZoom()
        {
            TransformGroup group = PhoneHostFull.RenderTransform as TransformGroup;
            if (group == null) return;
            double maxX = (_zoom - 1) * PhoneHostFull.ActualWidth / 2;
            double maxY = (_zoom - 1) * PhoneHostFull.ActualHeight / 2;
            _panX = Math.Max(-maxX, Math.Min(maxX, _panX));   // the picture can leave the screen, but never be lost
            _panY = Math.Max(-maxY, Math.Min(maxY, _panY));
            ScaleTransform scale = (ScaleTransform)group.Children[0];
            TranslateTransform shift = (TranslateTransform)group.Children[1];
            scale.ScaleX = _zoom;
            scale.ScaleY = _zoom;
            shift.X = _panX;
            shift.Y = _panY;
        }

        // 'focus' is the point (in window coordinates) that should stay under the cursor while zooming.
        private void SetZoom(double zoom, Point? focus)
        {
            zoom = Math.Max(1.0, Math.Min(4.0, zoom));
            double old = _zoom;
            if (focus.HasValue)
            {
                double px = focus.Value.X - PhoneHostFull.ActualWidth / 2;
                double py = focus.Value.Y - PhoneHostFull.ActualHeight / 2;
                _panX = px - (px - _panX) * zoom / old;
                _panY = py - (py - _panY) * zoom / old;
            }
            else
            {
                _panX *= zoom / old;
                _panY *= zoom / old;
            }
            _zoom = zoom;
            if (_zoom <= 1.0) { _panX = 0; _panY = 0; }
            ApplyZoom();
        }

        private void ResetZoom()
        {
            _zoom = 1;
            _panX = 0;
            _panY = 0;
            _panning = false;
            ApplyZoom();
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e)
        {
            SetZoom(_zoom * 1.25, null);
            ShowToast("Zoom " + (int)Math.Round(_zoom * 100) + "%");
        }

        private void ZoomOut_Click(object sender, RoutedEventArgs e)
        {
            SetZoom(_zoom / 1.25, null);
            ShowToast("Zoom " + (int)Math.Round(_zoom * 100) + "%");
        }

        private void ZoomFit_Click(object sender, RoutedEventArgs e)
        {
            SetZoom(1, null);
            ShowToast("Zoom 100%");
        }

        private void Full_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!ZoomAllowed()) return;
            SetZoom(_zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), e.GetPosition(FullLayer));
            e.Handled = true;
        }

        private void Full_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!ZoomAllowed() || _zoom <= 1.0) return;
            _panning = true;
            _dragStart = e.GetPosition(FullLayer);
            _panStartX = _panX;
            _panStartY = _panY;
            FullLayer.CaptureMouse();
        }

        private void Full_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_panning) return;
            _panning = false;
            FullLayer.ReleaseMouseCapture();
        }

        private void PanTo(MouseEventArgs e)
        {
            Point p = e.GetPosition(FullLayer);
            _panX = _panStartX + (p.X - _dragStart.X);
            _panY = _panStartY + (p.Y - _dragStart.Y);
            ApplyZoom();
        }
    }
}
