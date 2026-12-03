using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LegendaryExplorer.SharedUI.Controls
{
    public partial class HexBoxWPF
    {
        /// <summary>Clipboard format holding the raw bytes. Shared with the WinForms HexBox so copy/paste works between them.</summary>
        private const string BinaryDataCopyFormat = "HexboxBinData";

        private bool _shiftDown;
        private bool _mouseDown;
        /// <summary>Anchor of a shift or mouse selection.</summary>
        private HexBytePosition _bpiStart;
        private Point _lastMousePosition;
        private readonly DispatcherTimer _dragScrollTimer;

        private bool _abortFind;
        private long _findingPos;

        [GeneratedRegex("[^0-9A-Fa-f]")]
        private static partial Regex InvalidHexCharRegex();

        #region Keyboard

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || _mode == InputMode.None)
                return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (ProcessKeyDown(key, Keyboard.Modifiers))
                e.Handled = true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Handled || _mode == InputMode.None)
                return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftShift or Key.RightShift)
            {
                _shiftDown = false;
                e.Handled = true;
            }
            else if (key == Key.Insert && Keyboard.Modifiers == ModifierKeys.None)
            {
                InsertActive = !InsertActive;
                e.Handled = true;
            }
        }

        private bool ProcessKeyDown(Key key, ModifierKeys modifiers)
        {
            bool stringMode = _mode == InputMode.String;
            switch (modifiers)
            {
                case ModifierKeys.None:
                    switch (key)
                    {
                        case Key.Left: return stringMode ? PerformPosMoveLeftByte() : PerformPosMoveLeft();
                        case Key.Right: return stringMode ? PerformPosMoveRightByte() : PerformPosMoveRight();
                        case Key.Up: return KeyDown_Up();
                        case Key.Down: return KeyDown_Down();
                        case Key.PageUp: return KeyDown_PageUp();
                        case Key.PageDown: return KeyDown_PageDown();
                        case Key.Tab: return KeyDown_Tab();
                        case Key.Back: return KeyDown_Back();
                        case Key.Delete: return KeyDown_Delete();
                        case Key.Home: return KeyDown_Home();
                        case Key.End: return KeyDown_End();
                    }
                    break;
                case ModifierKeys.Shift:
                    switch (key)
                    {
                        case Key.Left: return KeyDown_ShiftLeft();
                        case Key.Right: return KeyDown_ShiftRight();
                        case Key.Up: return KeyDown_ShiftUp();
                        case Key.Down: return KeyDown_ShiftDown();
                        case Key.LeftShift:
                        case Key.RightShift: return KeyDown_ShiftKey();
                        case Key.Tab when stringMode: return KeyDown_ShiftTab();
                    }
                    break;
                case ModifierKeys.Control:
                    switch (key)
                    {
                        case Key.C: Copy(); return true;
                        case Key.X: Cut(); return true;
                        case Key.V: Paste(); return true;
                        case Key.A: SelectAll(); return true;
                    }
                    break;
                case ModifierKeys.Control | ModifierKeys.Shift:
                    switch (key)
                    {
                        case Key.C: CopyHex(); return true;
                        case Key.V: PasteHex(); return true;
                    }
                    break;
            }

            // Any other key brings the caret back into view but is left for the rest of the app.
            ScrollByteIntoView();
            return false;
        }

        private bool KeyDown_Up()
        {
            long pos = _bytePos;
            int cp = _byteCharacterPos;

            if (!(pos == 0 && cp == 0))
            {
                pos = Math.Max(-1, pos - _iHexMaxHBytes);
                if (pos == -1)
                    return true;

                SetPosition(pos);

                if (pos < _startByte)
                    PerformScrollLineUp();

                UpdateCaret();
                InvalidateVisual();
            }

            ScrollByteIntoView();
            ReleaseSelection();
            return true;
        }

        private bool KeyDown_Down()
        {
            long pos = _bytePos;
            int cp = _byteCharacterPos;
            long length = _byteProvider.Length;

            if (pos == length && cp == 0)
                return true;

            pos = Math.Min(length, pos + _iHexMaxHBytes);
            if (pos == length)
                cp = 0;

            SetPosition(pos, cp);

            if (pos > _endByte - 1)
                PerformScrollLineDown();

            UpdateCaret();
            ScrollByteIntoView();
            ReleaseSelection();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_PageUp()
        {
            long pos = _bytePos;
            int cp = _byteCharacterPos;

            if (pos == 0 && cp == 0)
                return true;

            pos = Math.Max(0, pos - _iHexMaxBytes);
            if (pos == 0)
                return true;

            SetPosition(pos);

            if (pos < _startByte)
                PerformScrollPageUp();

            ReleaseSelection();
            UpdateCaret();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_PageDown()
        {
            long pos = _bytePos;
            int cp = _byteCharacterPos;
            long length = _byteProvider.Length;

            if (pos == length && cp == 0)
                return true;

            pos = Math.Min(length, pos + _iHexMaxBytes);
            if (pos == length)
                cp = 0;

            SetPosition(pos, cp);

            if (pos > _endByte - 1)
                PerformScrollPageDown();

            ReleaseSelection();
            UpdateCaret();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_ShiftLeft()
        {
            long pos = _bytePos;
            long sel = _selectionLength;

            if (pos + sel < 1)
                return true;

            if (pos + sel <= _bpiStart.Index)
            {
                if (pos == 0)
                    return true;
                pos--;
                sel++;
            }
            else
            {
                sel = Math.Max(0, sel - 1);
            }

            ScrollByteIntoView();
            InternalSelect(pos, sel);
            return true;
        }

        private bool KeyDown_ShiftUp()
        {
            long pos = _bytePos;
            long sel = _selectionLength;

            if (pos < _iHexMaxHBytes && pos <= _bpiStart.Index)
                return true;

            if (_bpiStart.Index >= pos + sel)
            {
                pos -= _iHexMaxHBytes;
                sel += _iHexMaxHBytes;
                InternalSelect(pos, sel);
                ScrollByteIntoView();
            }
            else
            {
                sel -= _iHexMaxHBytes;
                if (sel < 0)
                {
                    pos = _bpiStart.Index + sel;
                    sel = -sel;
                    InternalSelect(pos, sel);
                    ScrollByteIntoView();
                }
                else
                {
                    sel -= _iHexMaxHBytes;
                    InternalSelect(pos, sel);
                    ScrollByteIntoView(pos + sel);
                }
            }
            return true;
        }

        private bool KeyDown_ShiftRight()
        {
            long pos = _bytePos;
            long sel = _selectionLength;

            if (pos + sel >= _byteProvider.Length)
                return true;

            if (_bpiStart.Index <= pos)
            {
                sel++;
                InternalSelect(pos, sel);
                ScrollByteIntoView(pos + sel);
            }
            else
            {
                pos++;
                sel = Math.Max(0, sel - 1);
                InternalSelect(pos, sel);
                ScrollByteIntoView();
            }
            return true;
        }

        private bool KeyDown_ShiftDown()
        {
            long pos = _bytePos;
            long sel = _selectionLength;
            long max = _byteProvider.Length;

            if (pos + sel + _iHexMaxHBytes > max)
                return true;

            if (_bpiStart.Index <= pos)
            {
                sel += _iHexMaxHBytes;
                InternalSelect(pos, sel);
                ScrollByteIntoView(pos + sel);
            }
            else
            {
                sel -= _iHexMaxHBytes;
                if (sel < 0)
                {
                    pos = _bpiStart.Index;
                    sel = -sel;
                }
                else
                {
                    pos += _iHexMaxHBytes;
                }

                InternalSelect(pos, sel);
                ScrollByteIntoView();
            }
            return true;
        }

        /// <summary>Tab switches from the hex view to the string view; otherwise it moves focus on.</summary>
        private bool KeyDown_Tab()
        {
            if (_stringViewVisible && _mode == InputMode.Hex)
            {
                _mode = InputMode.String;
                _byteCharacterPos = 0;
                ScrollByteIntoView();
                ReleaseSelection();
                UpdateCaret();
                InvalidateVisual();
                return true;
            }

            MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            return true;
        }

        /// <summary>Shift+Tab in the string view switches back to the hex view.</summary>
        private bool KeyDown_ShiftTab()
        {
            if (_mode == InputMode.String)
            {
                _shiftDown = false;
                _mode = InputMode.Hex;
                ScrollByteIntoView();
                ReleaseSelection();
                UpdateCaret();
                InvalidateVisual();
                return true;
            }

            MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
            return true;
        }

        private bool KeyDown_Back()
        {
            if (!_byteProvider.SupportsDeleteBytes() || ReadOnly)
                return true;

            long pos = _bytePos;
            long sel = _selectionLength;
            int cp = _byteCharacterPos;

            long startDelete = cp == 0 && sel == 0 ? pos - 1 : pos;
            if (startDelete < 0 && sel < 1)
                return true;

            long bytesToDelete = sel > 0 ? sel : 1;
            _byteProvider.DeleteBytes(Math.Max(0, startDelete), bytesToDelete);
            UpdateScrollSize();

            if (sel == 0)
                PerformPosMoveLeftByte();

            ReleaseSelection();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_Delete()
        {
            if (!_byteProvider.SupportsDeleteBytes() || ReadOnly)
                return true;

            long pos = _bytePos;
            long sel = _selectionLength;

            if (pos >= _byteProvider.Length)
                return true;

            long bytesToDelete = sel > 0 ? sel : 1;
            _byteProvider.DeleteBytes(pos, bytesToDelete);

            UpdateScrollSize();
            ReleaseSelection();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_Home()
        {
            if (_bytePos < 1)
                return true;

            SetPosition(0, 0);
            ScrollByteIntoView();
            UpdateCaret();
            ReleaseSelection();
            return true;
        }

        private bool KeyDown_End()
        {
            long length = _byteProvider.Length;
            if (_bytePos >= length - 1)
                return true;

            SetPosition(length, 0);
            ScrollByteIntoView();
            UpdateCaret();
            ReleaseSelection();
            return true;
        }

        /// <summary>Pressing Shift anchors a keyboard selection at the caret.</summary>
        private bool KeyDown_ShiftKey()
        {
            if (_mouseDown || _shiftDown)
                return true;

            _shiftDown = true;

            if (_selectionLength > 0)
                return true;

            _bpiStart = new HexBytePosition(_bytePos, _byteCharacterPos);
            return true;
        }

        private bool PerformPosMoveLeft()
        {
            long pos = _bytePos;
            long sel = _selectionLength;
            int cp = _byteCharacterPos;

            if (sel != 0)
            {
                SetPosition(pos, 0);
                ReleaseSelection();
            }
            else
            {
                if (pos == 0 && cp == 0)
                    return true;

                if (cp > 0)
                {
                    cp--;
                }
                else
                {
                    pos = Math.Max(0, pos - 1);
                    cp++;
                }

                SetPosition(pos, cp);

                if (pos < _startByte)
                    PerformScrollLineUp();
                UpdateCaret();
                InvalidateVisual();
            }

            ScrollByteIntoView();
            return true;
        }

        private bool PerformPosMoveRight()
        {
            long pos = _bytePos;
            int cp = _byteCharacterPos;
            long sel = _selectionLength;
            long length = _byteProvider.Length;

            if (sel != 0)
            {
                pos += sel;
                SetPosition(pos, 0);
                ReleaseSelection();
            }
            else if (!(pos == length && cp == 0))
            {
                if (cp > 0)
                {
                    pos = Math.Min(length, pos + 1);
                    cp = 0;
                }
                else
                {
                    cp++;
                }

                SetPosition(pos, cp);

                if (pos > _endByte - 1)
                    PerformScrollLineDown();
                UpdateCaret();
                InvalidateVisual();
            }

            ScrollByteIntoView();
            return true;
        }

        private bool PerformPosMoveLeftByte()
        {
            long pos = _bytePos;
            if (pos == 0)
                return true;

            pos = Math.Max(0, pos - 1);
            SetPosition(pos, 0);

            if (pos < _startByte)
                PerformScrollLineUp();
            UpdateCaret();
            ScrollByteIntoView();
            InvalidateVisual();
            return true;
        }

        private bool PerformPosMoveRightByte()
        {
            long pos = _bytePos;
            long length = _byteProvider.Length;
            if (pos == length)
                return true;

            pos = Math.Min(length, pos + 1);
            SetPosition(pos, 0);

            if (pos > _endByte - 1)
                PerformScrollLineDown();
            UpdateCaret();
            ScrollByteIntoView();
            InvalidateVisual();
            return true;
        }

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            base.OnTextInput(e);
            if (e.Handled || _mode == InputMode.None || string.IsNullOrEmpty(e.Text))
                return;

            bool handled = false;
            foreach (char c in e.Text)
                handled |= _mode == InputMode.String ? ProcessStringChar(c) : ProcessHexChar(c);
            if (handled)
                e.Handled = true;
        }

        /// <summary>Typing a hex digit in the hex view overwrites (or inserts) the nibble at the caret.</summary>
        private bool ProcessHexChar(char c)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control || !Uri.IsHexDigit(c))
                return false;

            bool sw = _byteProvider.SupportsWriteByte();
            bool si = _byteProvider.SupportsInsertBytes();
            bool sd = _byteProvider.SupportsDeleteBytes();

            long pos = _bytePos;
            long sel = _selectionLength;
            int cp = _byteCharacterPos;
            long length = _byteProvider.Length;

            if ((!sw && pos != length) || (!si && pos == length))
                return false;

            if (ReadOnly)
                return true;

            bool isInsertMode = pos == length;

            // Insert when insert mode is on and the caret is on a byte boundary.
            if (!isInsertMode && si && InsertActive && cp == 0)
                isInsertMode = true;

            if (sd && si && sel > 0)
            {
                _byteProvider.DeleteBytes(pos, sel);
                isInsertMode = true;
                cp = 0;
                SetPosition(pos, cp);
            }

            ReleaseSelection();

            byte currentByte = isInsertMode ? (byte)0 : _byteProvider.ReadByte(pos);
            int nibble = HexDigitValue(c);
            byte newByte = cp == 0
                ? (byte)((nibble << 4) | (currentByte & 0x0F))
                : (byte)((currentByte & 0xF0) | nibble);

            if (isInsertMode)
                _byteProvider.InsertBytes(pos, [newByte]);
            else
                _byteProvider.WriteByte(pos, newByte);

            PerformPosMoveRight();
            InvalidateVisual();
            return true;
        }

        private static int HexDigitValue(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => c - 'A' + 10
        };

        /// <summary>Typing in the string view overwrites (or inserts) the byte at the caret.</summary>
        private bool ProcessStringChar(char c)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control || char.IsControl(c))
                return false;

            bool sw = _byteProvider.SupportsWriteByte();
            bool si = _byteProvider.SupportsInsertBytes();
            bool sd = _byteProvider.SupportsDeleteBytes();

            long pos = _bytePos;
            long sel = _selectionLength;
            long length = _byteProvider.Length;

            if ((!sw && pos != length) || (!si && pos == length))
                return false;

            if (ReadOnly)
                return true;

            bool isInsertMode = pos == length;

            if (!isInsertMode && si && InsertActive)
                isInsertMode = true;

            if (sd && si && sel > 0)
            {
                _byteProvider.DeleteBytes(pos, sel);
                isInsertMode = true;
                SetPosition(pos, 0);
            }

            ReleaseSelection();

            byte b = ByteCharConverter.ToByte(c);
            if (isInsertMode)
                _byteProvider.InsertBytes(pos, [b]);
            else
                _byteProvider.WriteByte(pos, b);

            PerformPosMoveRightByte();
            InvalidateVisual();
            return true;
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            UpdateCaret();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            _shiftDown = false;
            UpdateCaret();
        }

        #endregion

        #region Mouse

        private bool IsFromScrollBar(object originalSource)
        {
            for (var d = originalSource as DependencyObject; d != null && d != this; d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            {
                if (d == _vScrollBar)
                    return true;
            }
            return false;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Handled || IsFromScrollBar(e.OriginalSource))
                return;

            if (!IsKeyboardFocused)
                Focus();

            if (e.ChangedButton != MouseButton.Left)
                return;

            Point p = e.GetPosition(this);
            SetCaretPosition(p);
            BeginMouseSelection(p);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_mouseDown)
                return;

            _lastMousePosition = e.GetPosition(this);
            UpdateMouseSelection(_lastMousePosition);

            // Keep scrolling while the pointer is dragged above or below the data.
            bool outside = _lastMousePosition.Y < _recHex.Top || _lastMousePosition.Y > _recHex.Bottom;
            if (outside && !_dragScrollTimer.IsEnabled)
                _dragScrollTimer.Start();
            else if (!outside)
                _dragScrollTimer.Stop();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.ChangedButton == MouseButton.Left && _mouseDown)
            {
                EndMouseSelection();
                e.Handled = true;
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            _mouseDown = false;
            _dragScrollTimer.Stop();
        }

        private void DragScrollTimer_Tick(object sender, EventArgs e)
        {
            if (!_mouseDown)
            {
                _dragScrollTimer.Stop();
                return;
            }
            UpdateMouseSelection(_lastMousePosition);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Handled || _scrollVmax <= 0)
                return;

            int linesPerNotch = SystemParameters.WheelScrollLines;
            if (linesPerNotch < 0)
                linesPerNotch = Math.Max(1, _iHexMaxVBytes);

            // Accumulate so high-resolution wheels and touchpads scroll smoothly instead of not at all.
            _wheelRemainder += e.Delta * linesPerNotch;
            int lines = _wheelRemainder / Mouse.MouseWheelDeltaForOneLine;
            _wheelRemainder -= lines * Mouse.MouseWheelDeltaForOneLine;
            PerformScrollLines(-lines);
            e.Handled = true;
        }

        private void BeginMouseSelection(Point p)
        {
            if (_mode == InputMode.None)
                return;

            _mouseDown = true;
            _lastMousePosition = p;
            CaptureMouse();

            if (!_shiftDown)
            {
                _bpiStart = new HexBytePosition(_bytePos, _byteCharacterPos);
                ReleaseSelection();
            }
            else
            {
                UpdateMouseSelection(p);
            }
        }

        private void UpdateMouseSelection(Point p)
        {
            if (!_mouseDown || _byteProvider == null)
                return;

            HexBytePosition bpi = _mode == InputMode.String ? GetStringBytePositionInfo(p) : GetHexBytePositionInfo(p);
            long selEnd = bpi.Index;
            long realselStart;
            long realselLength;

            if (selEnd < _bpiStart.Index)
            {
                realselStart = selEnd;
                realselLength = _bpiStart.Index - selEnd;
            }
            else if (selEnd > _bpiStart.Index)
            {
                realselStart = _bpiStart.Index;
                realselLength = selEnd - realselStart;
            }
            else
            {
                realselStart = _bytePos;
                realselLength = 0;
            }

            if (realselStart != _bytePos || realselLength != _selectionLength)
            {
                InternalSelect(realselStart, realselLength);
                ScrollByteIntoView(bpi.Index);
            }
        }

        private void EndMouseSelection()
        {
            _mouseDown = false;
            _dragScrollTimer.Stop();
            if (IsMouseCaptured)
                ReleaseMouseCapture();
        }

        /// <summary>Moves the caret to the clicked nibble or character and activates that view.</summary>
        private void SetCaretPosition(Point p)
        {
            if (_byteProvider == null || _mode == InputMode.None)
                return;

            if (_recHex.Contains(p))
            {
                HexBytePosition bpi = GetHexBytePositionInfo(p);
                SetPosition(bpi.Index, bpi.CharacterPosition);
                _mode = InputMode.Hex;
                UpdateCaret();
                InvalidateVisual();
            }
            else if (!_recStringView.IsEmpty && _recStringView.Contains(p))
            {
                HexBytePosition bpi = GetStringBytePositionInfo(p);
                SetPosition(bpi.Index, bpi.CharacterPosition);
                _mode = InputMode.String;
                UpdateCaret();
                InvalidateVisual();
            }
        }

        private HexBytePosition GetHexBytePositionInfo(Point p)
        {
            int iX = (int)Math.Floor((p.X - _recHex.X) / _cw);
            long iY = (long)Math.Floor((p.Y - _recHex.Y) / _ch);
            iX = Math.Clamp(iX, 0, _iHexMaxHBytes * 3 - 1);

            long length = _byteProvider.Length;
            long bytePos = Math.Min(length, _startByte + _iHexMaxHBytes * iY + iX / 3);
            int byteCharacterPos = Math.Min(iX % 3, 1);

            if (bytePos == length)
                byteCharacterPos = 0;

            return bytePos < 0 ? new HexBytePosition(0, 0) : new HexBytePosition(bytePos, byteCharacterPos);
        }

        private HexBytePosition GetStringBytePositionInfo(Point p)
        {
            int iX = (int)Math.Floor((p.X - _recStringView.X) / _cw);
            long iY = (long)Math.Floor((p.Y - _recStringView.Y) / _ch);
            iX = Math.Clamp(iX, 0, _iHexMaxHBytes - 1);

            long bytePos = Math.Min(_byteProvider.Length, _startByte + _iHexMaxHBytes * iY + iX);
            return bytePos < 0 ? new HexBytePosition(0, 0) : new HexBytePosition(bytePos, 0);
        }

        #endregion

        #region Context menu

        private MenuItem _cutMenuItem;
        private MenuItem _copyMenuItem;
        private MenuItem _pasteMenuItem;
        private MenuItem _selectAllMenuItem;

        private ContextMenu BuildContextMenu()
        {
            _cutMenuItem = new MenuItem { Header = "Cut", InputGestureText = "Ctrl+X" };
            _cutMenuItem.Click += (_, _) => Cut();
            _copyMenuItem = new MenuItem { Header = "Copy", InputGestureText = "Ctrl+C" };
            _copyMenuItem.Click += (_, _) => Copy();
            _pasteMenuItem = new MenuItem { Header = "Paste", InputGestureText = "Ctrl+V" };
            _pasteMenuItem.Click += (_, _) => Paste();
            _selectAllMenuItem = new MenuItem { Header = "Select All", InputGestureText = "Ctrl+A" };
            _selectAllMenuItem.Click += (_, _) => SelectAll();

            var menu = new ContextMenu();
            menu.Items.Add(_cutMenuItem);
            menu.Items.Add(_copyMenuItem);
            menu.Items.Add(_pasteMenuItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(_selectAllMenuItem);
            return menu;
        }

        private void HexBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (_byteProvider == null)
            {
                e.Handled = true;
                return;
            }

            _cutMenuItem.IsEnabled = CanCut();
            _copyMenuItem.IsEnabled = CanCopy();
            _pasteMenuItem.IsEnabled = CanPaste();
            _selectAllMenuItem.IsEnabled = CanSelectAll();
        }

        #endregion

        #region Clipboard

        private static IDataObject GetClipboardData()
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    return Clipboard.GetDataObject();
                }
                catch (COMException)
                {
                    // Another process has the clipboard open.
                    Thread.Sleep(20);
                }
                catch (ExternalException)
                {
                    Thread.Sleep(20);
                }
            }
            return null;
        }

        private static void SetClipboardData(DataObject data)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Clipboard.SetDataObject(data, true);
                    return;
                }
                catch (ExternalException)
                {
                    Thread.Sleep(20);
                }
            }
        }

        private byte[] GetCopyData()
        {
            if (!CanCopy())
                return [];

            var buffer = new byte[_selectionLength];
            for (long i = 0; i < _selectionLength; i++)
                buffer[i] = _byteProvider.ReadByte(_bytePos + i);
            return buffer;
        }

        private static DataObject CreateClipboardData(byte[] buffer, string text)
        {
            var data = new DataObject();
            data.SetData(BinaryDataCopyFormat, new MemoryStream(buffer, 0, buffer.Length, false, true));
            data.SetText(text);
            return data;
        }

        /// <summary>
        /// Copies the selection. From the hex view the text is hex digits ("0A0B"); from the string view it is ASCII.
        /// The raw bytes are always included for pasting into a hex box.
        /// </summary>
        public void Copy()
        {
            if (!CanCopy())
                return;

            byte[] buffer = GetCopyData();
            string text = _mode == InputMode.Hex ? Convert.ToHexString(buffer) : Encoding.ASCII.GetString(buffer);
            SetClipboardData(CreateClipboardData(buffer, text));

            UpdateCaret();
            ScrollByteIntoView();
            InvalidateVisual();

            OnCopied(EventArgs.Empty);
        }

        /// <summary>Copies the selection as space-separated hex ("0A 0B").</summary>
        public void CopyHex()
        {
            if (!CanCopy())
                return;

            byte[] buffer = GetCopyData();
            SetClipboardData(CreateClipboardData(buffer, ConvertBytesToHex(buffer)));

            UpdateCaret();
            ScrollByteIntoView();
            InvalidateVisual();

            OnCopiedHex(EventArgs.Empty);
        }

        public bool CanCopy() => _selectionLength >= 1 && _byteProvider != null;

        /// <summary>Copies the selection to the clipboard and deletes it.</summary>
        public void Cut()
        {
            if (!CanCut())
                return;

            Copy();

            _byteProvider.DeleteBytes(_bytePos, _selectionLength);
            _byteCharacterPos = 0;
            UpdateCaret();
            ScrollByteIntoView();
            ReleaseSelection();
            InvalidateVisual();
        }

        public bool CanCut()
        {
            if (ReadOnly || !IsEnabled || _byteProvider == null)
                return false;
            return _selectionLength >= 1 && _byteProvider.SupportsDeleteBytes();
        }

        /// <summary>
        /// Replaces the selection with the clipboard. Raw bytes from a hex box are used as-is; in the hex view a hex
        /// string (with or without spaces) is parsed as bytes; anything else is inserted as ASCII.
        /// </summary>
        public void Paste()
        {
            if (!CanPaste())
                return;

            IDataObject data = GetClipboardData();
            if (data == null)
                return;

            byte[] buffer = null;
            if (data.GetDataPresent(BinaryDataCopyFormat))
            {
                buffer = ReadBinaryClipboardData(data);
            }
            if (buffer == null && data.GetDataPresent(DataFormats.UnicodeText, true))
            {
                string text = data.GetData(DataFormats.UnicodeText, true) as string ?? string.Empty;
                bool hexString = !InvalidHexCharRegex().IsMatch(text) && text.Length % 2 == 0;
                if (!hexString)
                {
                    string spaceless = text.Replace(" ", "");
                    if (!InvalidHexCharRegex().IsMatch(spaceless) && spaceless.Length % 2 == 0)
                    {
                        hexString = true;
                        text = spaceless;
                    }
                }
                if (hexString && _mode == InputMode.Hex)
                {
                    try
                    {
                        buffer = Convert.FromHexString(text);
                    }
                    catch (FormatException)
                    {
                        buffer = null;
                    }
                }
                buffer ??= Encoding.ASCII.GetBytes(text);
            }
            if (buffer == null)
                return;

            if (_selectionLength > 0)
                _byteProvider.DeleteBytes(_bytePos, _selectionLength);

            _byteProvider.InsertBytes(_bytePos, buffer);
            SetPosition(_bytePos + buffer.Length, 0);

            ReleaseSelection();
            ScrollByteIntoView();
            UpdateCaret();
            InvalidateVisual();
        }

        private static byte[] ReadBinaryClipboardData(IDataObject data)
        {
            try
            {
                switch (data.GetData(BinaryDataCopyFormat))
                {
                    case MemoryStream ms:
                        return ms.ToArray();
                    case Stream stream:
                        using (var copy = new MemoryStream())
                        {
                            stream.CopyTo(copy);
                            return copy.ToArray();
                        }
                    case byte[] bytes:
                        return bytes;
                }
            }
            catch (ExternalException)
            {
            }
            return null;
        }

        public bool CanPaste()
        {
            if (ReadOnly || !IsEnabled)
                return false;
            if (_byteProvider == null || !_byteProvider.SupportsInsertBytes())
                return false;
            if (!_byteProvider.SupportsDeleteBytes() && _selectionLength > 0)
                return false;

            IDataObject data = GetClipboardData();
            return data != null && (data.GetDataPresent(BinaryDataCopyFormat) || data.GetDataPresent(DataFormats.UnicodeText, true));
        }

        public bool CanPasteHex()
        {
            if (!CanPaste())
                return false;

            IDataObject data = GetClipboardData();
            return data != null && data.GetDataPresent(DataFormats.UnicodeText, true)
                && ConvertHexToBytes(data.GetData(DataFormats.UnicodeText, true) as string) != null;
        }

        /// <summary>Replaces the selection with the clipboard's space-separated hex text ("0A 0B").</summary>
        public void PasteHex()
        {
            if (!CanPaste())
                return;

            IDataObject data = GetClipboardData();
            if (data == null || !data.GetDataPresent(DataFormats.UnicodeText, true))
                return;

            byte[] buffer = ConvertHexToBytes(data.GetData(DataFormats.UnicodeText, true) as string);
            if (buffer == null)
                return;

            if (_selectionLength > 0)
                _byteProvider.DeleteBytes(_bytePos, _selectionLength);

            _byteProvider.InsertBytes(_bytePos, buffer);
            SetPosition(_bytePos + buffer.Length, 0);

            ReleaseSelection();
            ScrollByteIntoView();
            UpdateCaret();
            InvalidateVisual();
        }

        private string ConvertBytesToHex(byte[] data)
        {
            var sb = new StringBuilder(data.Length * 3);
            Span<char> hexChars = stackalloc char[2];
            foreach (byte b in data)
            {
                FormatByte(b, hexChars);
                sb.Append(hexChars).Append(' ');
            }
            if (sb.Length > 0)
                sb.Length--;
            return sb.ToString();
        }

        /// <summary>Parses space-separated hex ("0A 0B"). Returns null if any part is not a byte.</summary>
        private static byte[] ConvertHexToBytes(string hex)
        {
            if (string.IsNullOrEmpty(hex))
                return null;
            string[] parts = hex.Trim().Split(' ');
            var bytes = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.CurrentCulture, out bytes[i]))
                    return null;
            }
            return bytes;
        }

        #endregion

        #region Find

        /// <summary>
        /// Searches forward from the end of the selection and selects the match.
        /// </summary>
        /// <returns>The match position, -1 if there is none, or -2 if <see cref="AbortFind"/> was called.</returns>
        public long Find(HexBoxFindOptions options)
        {
            long startIndex = SelectionStart + SelectionLength;
            int match = 0;

            byte[] buffer1;
            byte[] buffer2 = null;
            if (options.Type == HexBoxFindType.Text && options.MatchCase)
            {
                if (options.FindBuffer == null || options.FindBuffer.Length == 0)
                    throw new ArgumentException("FindBuffer can not be null when Type is Text and MatchCase is true");
                buffer1 = options.FindBuffer;
            }
            else if (options.Type == HexBoxFindType.Text)
            {
                if (options.FindBufferLowerCase == null || options.FindBufferLowerCase.Length == 0)
                    throw new ArgumentException("FindBufferLowerCase can not be null when Type is Text and MatchCase is false");
                if (options.FindBufferUpperCase == null || options.FindBufferUpperCase.Length == 0)
                    throw new ArgumentException("FindBufferUpperCase can not be null when Type is Text and MatchCase is false");
                if (options.FindBufferLowerCase.Length != options.FindBufferUpperCase.Length)
                    throw new ArgumentException("FindBufferLowerCase and FindBufferUpperCase must have the same size when Type is Text and MatchCase is false");
                buffer1 = options.FindBufferLowerCase;
                buffer2 = options.FindBufferUpperCase;
            }
            else
            {
                if (options.Hex == null || options.Hex.Length == 0)
                    throw new ArgumentException("Hex can not be null when Type is Hex");
                buffer1 = options.Hex;
            }

            int buffer1Length = buffer1.Length;
            _abortFind = false;

            for (long pos = startIndex; pos < _byteProvider.Length; pos++)
            {
                if (_abortFind)
                    return -2;

                byte compareByte = _byteProvider.ReadByte(pos);
                bool isMatch = compareByte == buffer1[match] || (buffer2 != null && compareByte == buffer2[match]);
                if (!isMatch)
                {
                    pos -= match;
                    match = 0;
                    _findingPos = pos;
                    continue;
                }

                match++;

                if (match == buffer1Length)
                {
                    long bytePos = pos - buffer1Length + 1;
                    Select(bytePos, buffer1Length);
                    ScrollByteIntoView(_bytePos + _selectionLength);
                    ScrollByteIntoView(_bytePos);
                    return bytePos;
                }
            }

            return -1;
        }

        /// <summary>Aborts a running <see cref="Find"/>.</summary>
        public void AbortFind() => _abortFind = true;

        /// <summary>The position <see cref="Find"/> has reached.</summary>
        public long CurrentFindingPosition => _findingPos;

        #endregion
    }
}
