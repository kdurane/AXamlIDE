// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using Avalonia;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Avalonia.Media;

namespace AvaloniaEdit.Editing
{
    internal sealed class SelectionLayer : Layer
    {
        private readonly TextArea _textArea;

        public SelectionLayer(TextArea textArea) : base(textArea.TextView, KnownLayer.Selection)
        {
            IsHitTestVisible = false;

            _textArea = textArea;

            TextViewWeakEventManager.VisualLinesChanged.AddHandler(TextView, ReceiveWeakEvent);
            TextViewWeakEventManager.ScrollOffsetChanged.AddHandler(TextView, ReceiveWeakEvent);
        }

        private void ReceiveWeakEvent(object sender, EventArgs e)
        {
            InvalidateVisual();
        }

        public override void Render(DrawingContext drawingContext)
        {
            if (!_textArea.TextView.VisualLinesValid)
            {
                return;
            }

            base.Render(drawingContext);

            var selectionBorder = _textArea.SelectionBorder;

            var geoBuilder = new BackgroundGeometryBuilder
            {
                AlignToWholePixels = true,
                BorderThickness = selectionBorder?.Thickness ?? 0,
                ExtendToFullWidthAtLineEnd = _textArea.Selection.EnableVirtualSpace,
                CornerRadius = _textArea.SelectionCornerRadius
            };

            foreach (var segment in _textArea.Selection.Segments)
            {
                var lineBreaks = geoBuilder.ExtendToFullWidthAtLineEnd ? null : SelectedLineBreaks(TextView, segment);
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(TextView, segment, geoBuilder.ExtendToFullWidthAtLineEnd))
                    geoBuilder.AddRectangle(TextView, WidenAtLineBreak(TextView, rect, lineBreaks));
            }

            var geometry = geoBuilder.CreateGeometry();
            if (geometry != null)
            {
                drawingContext.DrawGeometry(_textArea.SelectionBrush, selectionBorder, geometry);
            }
        }

        // A selected line break is drawn a space wide past the end of its line, as Visual Studio, VS Code and Rider
        // do; upstream draws it zero wide, so selecting from the end of a line to the start of the next showed a
        // one-pixel sliver.

        /// <summary>Where each selected line break is: its line's last row (top, bottom) and the x its text ends at.</summary>
        private static List<(double Top, double Bottom, double X)> SelectedLineBreaks(TextView textView, ISegment segment)
        {
            var breaks = new List<(double, double, double)>();
            var scroll = textView.ScrollOffset;
            foreach (var visualLine in textView.VisualLines)
            {
                var line = visualLine.LastDocumentLine;
                if (line.DelimiterLength == 0 || segment.Offset > line.EndOffset || segment.EndOffset <= line.EndOffset)
                    continue;   // the last line (no break), or its break isn't selected
                var row = visualLine.TextLines[visualLine.TextLines.Count - 1];
                var top = visualLine.GetTextLineVisualYPosition(row, VisualYPosition.LineTop) - scroll.Y;
                var bottom = visualLine.GetTextLineVisualYPosition(row, VisualYPosition.LineBottom) - scroll.Y;
                var x = visualLine.GetTextLineVisualXPosition(row, visualLine.VisualLength) - scroll.X;
                breaks.Add((top, bottom, x));
            }
            return breaks;
        }

        /// <summary>
        /// The rectangle widened to a space past a selected line break, if it reaches the break: one ending there, or the
        /// sliver drawn (EmptyLineSelectionWidth) for an empty line or a selection starting at the line end.
        /// </summary>
        private static Rect WidenAtLineBreak(TextView textView, Rect rect, List<(double Top, double Bottom, double X)> lineBreaks)
        {
            if (lineBreaks == null)
                return rect;
            var middle = rect.Center.Y;
            foreach (var (top, bottom, x) in lineBreaks)
            {
                var right = x + textView.WideSpaceWidth;
                if (middle >= top && middle <= bottom && rect.Right >= x - 0.5 && rect.Left <= x + 0.5 && rect.Right < right)
                    return rect.WithWidth(right - rect.Left);
            }
            return rect;
        }
    }
}
