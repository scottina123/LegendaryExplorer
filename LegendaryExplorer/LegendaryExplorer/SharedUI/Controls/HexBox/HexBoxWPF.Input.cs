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

        private bool _mouseDown;
        private Point _lastMousePosition;
        private readonly DispatcherTimer _dragScrollTimer;

        private volatile bool _abortFind;
        private long _findingPos;

        [GeneratedRegex("[^0-9A-Fa-f]")]
        private static partial Regex InvalidHexCharRegex();

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhitespaceRegex();

        #region Keyboard

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || IsFromSearchBar(e.OriginalSource))
                return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                FocusSearchBox();
                e.Handled = true;
                return;
            }

            if (_mode == InputMode.None)
                return;

            if (ProcessKeyDown(key, Keyboard.Modifiers))
                e.Handled = true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Handled || _mode == InputMode.None || IsFromSearchBar(e.OriginalSource))
                return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Insert && Keyboard.Modifiers == ModifierKeys.None)
            {
                InsertActive = !InsertActive;
                e.Handled = true;
            }
        }

        internal bool ProcessKeyDown(Key key, ModifierKeys modifiers)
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
                        case Key.F3 when _searchMatches.Count > 0: FindNextMatch(); return true;
                    }
                    break;
                case ModifierKeys.Shift:
                    switch (key)
                    {
                        case Key.Left: return KeyDown_ShiftLeft();
                        case Key.Right: return KeyDown_ShiftRight();
                        case Key.Up: return KeyDown_ShiftUp();
                        case Key.Down: return KeyDown_ShiftDown();
                        case Key.Home: return KeyDown_ShiftHome();
                        case Key.End: return KeyDown_ShiftEnd();
                        case Key.PageUp: return KeyDown_ShiftPageUp();
                        case Key.PageDown: return KeyDown_ShiftPageDown();
                        case Key.Tab when stringMode: return KeyDown_ShiftTab();
                        case Key.F3 when _searchMatches.Count > 0: FindPreviousMatch(); return true;
                    }
                    break;
                case ModifierKeys.Control:
                    switch (key)
                    {
                        case Key.C: Copy(); return true;
                        case Key.X: Cut(); return true;
                        case Key.V: Paste(); return true;
                        case Key.A: SelectAll(); return true;
                        case Key.F: FocusSearchBox(); return true;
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

            return false;
        }

        private bool MoveFilteredVisualRow(int rowDelta)
        {
            if (_filteredLogicalRows.Count == 0)
                return true;

            long logicalRow = Math.Max(0, _bytePos) / _iHexMaxHBytes;
            int col = (int)(Math.Max(0, _bytePos) - logicalRow * _iHexMaxHBytes);
            int currentVis = FindNearestVisualRowForLogicalRow(logicalRow);
            int targetVis = Math.Clamp(currentVis + rowDelta, 0, _filteredLogicalRows.Count - 1);

            long length = _byteProvider.Length;
            long pos = Math.Min(length, _filteredLogicalRows[targetVis] * _iHexMaxHBytes + col);
            int cp = pos == length ? 0 : _byteCharacterPos;
            SetPosition(pos, cp);
            ReleaseSelection();
            ScrollByteIntoView();
            UpdateCaret();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_Up()
        {
            if (IsRowFilterActive)
                return MoveFilteredVisualRow(-1);

            long pos = _bytePos;
            int cp = _byteCharacterPos;

            if (pos >= _iHexMaxHBytes)
            {
                pos -= _iHexMaxHBytes;
                SetPosition(pos, cp);

                if (pos < _startByte)
                    PerformScrollLineUp();

                UpdateCaret();
                InvalidateVisual();
            }

            ReleaseSelection();
            ScrollByteIntoView();
            return true;
        }

        private bool KeyDown_Down()
        {
            if (IsRowFilterActive)
                return MoveFilteredVisualRow(1);

            long pos = _bytePos;
            int cp = _byteCharacterPos;
            long length = _byteProvider.Length;

            if (pos < length || cp != 0)
            {
                pos = Math.Min(length, pos + _iHexMaxHBytes);
                if (pos == length)
                    cp = 0;

                SetPosition(pos, cp);

                if (pos > _endByte)
                    PerformScrollLineDown();

                UpdateCaret();
                InvalidateVisual();
            }

            ReleaseSelection();
            ScrollByteIntoView();
            return true;
        }

        private bool KeyDown_PageUp()
        {
            if (IsRowFilterActive)
                return MoveFilteredVisualRow(-Math.Max(1, _iHexMaxVBytes));

            long pos = _bytePos;
            int cp = _byteCharacterPos;

            if (pos > 0 || cp != 0)
            {
                long step = Math.Max(_iHexMaxHBytes, _iHexMaxBytes);
                pos = Math.Max(0, pos - step);
                if (pos == 0)
                    cp = 0;

                SetPosition(pos, cp);

                if (pos < _startByte)
                    PerformScrollPageUp();

                UpdateCaret();
                InvalidateVisual();
            }

            ReleaseSelection();
            ScrollByteIntoView();
            return true;
        }

        private bool KeyDown_PageDown()
        {
            if (IsRowFilterActive)
                return MoveFilteredVisualRow(Math.Max(1, _iHexMaxVBytes));

            long pos = _bytePos;
            int cp = _byteCharacterPos;
            long length = _byteProvider.Length;

            if (pos < length || cp != 0)
            {
                long step = Math.Max(_iHexMaxHBytes, _iHexMaxBytes);
                pos = Math.Min(length, pos + step);
                if (pos == length)
                    cp = 0;

                SetPosition(pos, cp);

                if (pos > _endByte)
                    PerformScrollPageDown();

                UpdateCaret();
                InvalidateVisual();
            }

            ReleaseSelection();
            ScrollByteIntoView();
            return true;
        }

        private bool ExtendSelectionTo(long newActiveEnd)
        {
            long length = _byteProvider.Length;
            newActiveEnd = Math.Clamp(newActiveEnd, 0, length);

            if (_selectionLength == 0)
                _selectionAnchor = _bytePos;

            _selectionActiveEnd = newActiveEnd;
            long selStart = Math.Min(_selectionAnchor, _selectionActiveEnd);
            long selLength = Math.Abs(_selectionActiveEnd - _selectionAnchor);

            InternalSelect(selStart, selLength, syncAnchor: false);
            ScrollByteIntoView(newActiveEnd);
            return true;
        }

        private long CurrentSelectionActiveEnd => _selectionLength == 0 ? _bytePos : _selectionActiveEnd;

        private bool KeyDown_ShiftLeft()
        {
            long active = CurrentSelectionActiveEnd;
            if (active <= 0)
                return true;
            return ExtendSelectionTo(active - 1);
        }

        private bool KeyDown_ShiftUp()
        {
            long active = CurrentSelectionActiveEnd;
            if (active < _iHexMaxHBytes)
                return true;
            return ExtendSelectionTo(active - _iHexMaxHBytes);
        }

        private bool KeyDown_ShiftRight()
        {
            long active = CurrentSelectionActiveEnd;
            if (active >= _byteProvider.Length)
                return true;
            return ExtendSelectionTo(active + 1);
        }

        private bool KeyDown_ShiftDown()
        {
            long active = CurrentSelectionActiveEnd;
            long max = _byteProvider.Length;
            if (active >= max)
                return true;
            return ExtendSelectionTo(Math.Min(max, active + _iHexMaxHBytes));
        }

        private bool KeyDown_ShiftHome() => ExtendSelectionTo(0);

        private bool KeyDown_ShiftEnd() => ExtendSelectionTo(_byteProvider.Length);

        private bool KeyDown_ShiftPageUp()
        {
            long step = Math.Max(_iHexMaxHBytes, _iHexMaxBytes);
            return ExtendSelectionTo(Math.Max(0, CurrentSelectionActiveEnd - step));
        }

        private bool KeyDown_ShiftPageDown()
        {
            long step = Math.Max(_iHexMaxHBytes, _iHexMaxBytes);
            return ExtendSelectionTo(Math.Min(_byteProvider.Length, CurrentSelectionActiveEnd + step));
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
                _mode = InputMode.Hex;
                _byteCharacterPos = 0;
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
            long length = _byteProvider.Length;

            long startDelete = cp == 0 && sel == 0 ? pos - 1 : pos;
            if (startDelete < 0 || startDelete >= length)
                return true;

            long bytesToDelete = Math.Min(sel > 0 ? sel : 1, length - startDelete);
            if (bytesToDelete <= 0)
                return true;

            _byteProvider.DeleteBytes(startDelete, bytesToDelete);
            SetPosition(Math.Min(startDelete, _byteProvider.Length), 0);
            ReleaseSelection();
            UpdateScrollSize();
            ScrollByteIntoView();
            UpdateCaret();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_Delete()
        {
            if (!_byteProvider.SupportsDeleteBytes() || ReadOnly)
                return true;

            long pos = _bytePos;
            long sel = _selectionLength;
            long length = _byteProvider.Length;

            if (pos < 0 || pos >= length)
                return true;

            long bytesToDelete = Math.Min(sel > 0 ? sel : 1, length - pos);
            if (bytesToDelete <= 0)
                return true;

            _byteProvider.DeleteBytes(pos, bytesToDelete);
            SetPosition(Math.Min(pos, _byteProvider.Length), 0);
            ReleaseSelection();
            UpdateScrollSize();
            ScrollByteIntoView();
            UpdateCaret();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_Home()
        {
            long target = IsRowFilterActive && _filteredLogicalRows.Count > 0
                ? _filteredLogicalRows[0] * _iHexMaxHBytes
                : 0;
            if (_bytePos == target && _byteCharacterPos == 0 && _selectionLength == 0)
            {
                ScrollByteIntoView();
                return true;
            }

            SetPosition(target, 0);
            ReleaseSelection();
            ScrollByteIntoView();
            UpdateCaret();
            InvalidateVisual();
            return true;
        }

        private bool KeyDown_End()
        {
            long length = _byteProvider.Length;
            long target = IsRowFilterActive && _filteredLogicalRows.Count > 0
                ? Math.Min(length, (_filteredLogicalRows[^1] + 1) * _iHexMaxHBytes - 1)
                : length;
            if (_bytePos == target && _byteCharacterPos == 0 && _selectionLength == 0)
            {
                ScrollByteIntoView();
                return true;
            }

            SetPosition(target, 0);
            ReleaseSelection();
            ScrollByteIntoView();
            UpdateCaret();
            InvalidateVisual();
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
                {
                    ScrollByteIntoView();
                    return true;
                }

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
                _selectionAnchor = _bytePos;
                _selectionActiveEnd = _bytePos;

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
                pos = Math.Min(length, pos + sel);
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
                _selectionAnchor = _bytePos;
                _selectionActiveEnd = _bytePos;

                if (pos > _endByte)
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
            long sel = _selectionLength;

            if (sel != 0)
            {
                SetPosition(pos, 0);
                ReleaseSelection();
                ScrollByteIntoView();
                return true;
            }

            if (pos == 0)
            {
                ScrollByteIntoView();
                return true;
            }

            pos = Math.Max(0, pos - 1);
            SetPosition(pos, 0);
            _selectionAnchor = _bytePos;
            _selectionActiveEnd = _bytePos;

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
            long sel = _selectionLength;
            long length = _byteProvider.Length;

            if (sel != 0)
            {
                SetPosition(Math.Min(length, pos + sel), 0);
                ReleaseSelection();
                ScrollByteIntoView();
                return true;
            }

            if (pos == length)
            {
                ScrollByteIntoView();
                return true;
            }

            pos = Math.Min(length, pos + 1);
            SetPosition(pos, 0);
            _selectionAnchor = _bytePos;
            _selectionActiveEnd = _bytePos;

            if (pos > _endByte)
                PerformScrollLineDown();
            UpdateCaret();
            ScrollByteIntoView();
            InvalidateVisual();
            return true;
        }

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            base.OnTextInput(e);
            if (e.Handled || _mode == InputMode.None || string.IsNullOrEmpty(e.Text) || IsFromSearchBar(e.OriginalSource))
                return;

            bool handled = false;
            foreach (char c in e.Text)
                handled |= _mode == InputMode.String ? ProcessStringChar(c) : ProcessHexChar(c);
            if (handled)
                e.Handled = true;
        }

        /// <summary>Typing a hex digit in the hex view overwrites (or inserts) the nibble at the caret.</summary>
        internal bool ProcessHexChar(char c)
        {
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0 || !Uri.IsHexDigit(c))
                return false;

            if (_bytePos < 0)
                return false;

            bool sw = _byteProvider.SupportsWriteByte();
            bool si = _byteProvider.SupportsInsertBytes();
            bool sd = _byteProvider.SupportsDeleteBytes();

            long pos = _bytePos;
            long sel = _selectionLength;
            int cp = _byteCharacterPos;
            long length = _byteProvider.Length;

            bool replacingSelection = sd && si && sel > 0;
            bool isInsertMode = pos == length || replacingSelection || (si && InsertActive && cp == 0);

            if (isInsertMode ? !si : !sw)
                return false;

            if (ReadOnly)
                return true;

            if (replacingSelection)
            {
                _byteProvider.DeleteBytes(pos, Math.Min(sel, length - pos));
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
        internal bool ProcessStringChar(char c)
        {
            ModifierKeys mods = Keyboard.Modifiers;
            // Allow AltGr (Control + Alt) for international characters, but reject Ctrl shortcuts.
            bool isCtrlShortcut = (mods & ModifierKeys.Control) != 0 && (mods & ModifierKeys.Alt) == 0;
            if (isCtrlShortcut || char.IsControl(c))
                return false;

            if (_bytePos < 0)
                return false;

            bool sw = _byteProvider.SupportsWriteByte();
            bool si = _byteProvider.SupportsInsertBytes();
            bool sd = _byteProvider.SupportsDeleteBytes();

            long pos = _bytePos;
            long sel = _selectionLength;
            long length = _byteProvider.Length;

            bool replacingSelection = sd && si && sel > 0;
            bool isInsertMode = pos == length || replacingSelection || (si && InsertActive);

            if (isInsertMode ? !si : !sw)
                return false;

            if (ReadOnly)
                return true;

            if (replacingSelection)
            {
                _byteProvider.DeleteBytes(pos, Math.Min(sel, length - pos));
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
            if (e.Handled || IsFromChildChrome(e.OriginalSource))
                return;

            if (!IsKeyboardFocused)
                Focus();

            if (e.ChangedButton != MouseButton.Left)
                return;

            Point p = e.GetPosition(this);
            bool inHex = _recHex.Contains(p);
            bool inString = !_recStringView.IsEmpty && _recStringView.Contains(p);
            if (!inHex && !inString)
                return;

            bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (!shiftHeld)
                SetCaretPosition(p);
            else if (inString)
                _mode = InputMode.String;
            else
                _mode = InputMode.Hex;

            BeginMouseSelection(p, shiftHeld);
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
            if (e.Handled || _scrollVmax <= 0 || IsFromChildChrome(e.OriginalSource))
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

        internal void BeginMouseSelection(Point p, bool shiftHeld)
        {
            if (_mode == InputMode.None || _byteProvider == null || (IsRowFilterActive && _filteredLogicalRows.Count == 0))
                return;

            _mouseDown = true;
            _lastMousePosition = p;
            CaptureMouse();

            if (!shiftHeld)
            {
                _selectionAnchor = _bytePos;
                _selectionActiveEnd = _bytePos;
                ReleaseSelection();
            }
            else
            {
                if (_selectionAnchor < 0)
                    _selectionAnchor = Math.Max(0, _bytePos);
                UpdateMouseSelection(p);
            }
        }

        internal void UpdateMouseSelection(Point p)
        {
            if (!_mouseDown || _byteProvider == null)
                return;

            HexBytePosition bpi = _mode == InputMode.String
                ? GetStringBytePositionInfo(p, forSelection: true)
                : GetHexBytePositionInfo(p, forSelection: true);
            long selEnd = bpi.Index;
            long realselStart;
            long realselLength;

            if (selEnd < _selectionAnchor)
            {
                realselStart = selEnd;
                realselLength = _selectionAnchor - selEnd;
            }
            else if (selEnd > _selectionAnchor)
            {
                realselStart = _selectionAnchor;
                realselLength = selEnd - realselStart;
            }
            else
            {
                realselStart = _selectionAnchor;
                realselLength = 0;
            }

            _selectionActiveEnd = selEnd;
            if (realselStart != _bytePos || realselLength != _selectionLength)
            {
                InternalSelect(realselStart, realselLength, syncAnchor: false);
                ScrollByteIntoView(bpi.Index);
            }
        }

        internal void EndMouseSelection()
        {
            _mouseDown = false;
            _dragScrollTimer.Stop();
            if (IsMouseCaptured)
                ReleaseMouseCapture();
        }

        /// <summary>Moves the caret to the clicked nibble or character and activates that view.</summary>
        internal void SetCaretPosition(Point p)
        {
            if (_byteProvider == null || _mode == InputMode.None || (IsRowFilterActive && _filteredLogicalRows.Count == 0))
                return;

            if (_recHex.Contains(p))
            {
                _mode = InputMode.Hex;
                HexBytePosition bpi = GetHexBytePositionInfo(p, forSelection: false);
                SetPosition(bpi.Index, bpi.CharacterPosition);
                UpdateCaret();
                InvalidateVisual();
            }
            else if (!_recStringView.IsEmpty && _recStringView.Contains(p))
            {
                _mode = InputMode.String;
                HexBytePosition bpi = GetStringBytePositionInfo(p, forSelection: false);
                SetPosition(bpi.Index, bpi.CharacterPosition);
                UpdateCaret();
                InvalidateVisual();
            }
        }

        private long ResolveLogicalRowForScreenRow(long screenRow)
        {
            long visualRow = _scrollVpos + screenRow;
            if (IsRowFilterActive)
            {
                if (_filteredLogicalRows.Count == 0)
                    return 0;
                int clamped = (int)Math.Clamp(visualRow, 0, _filteredLogicalRows.Count - 1);
                return _filteredLogicalRows[clamped];
            }
            return Math.Max(0, visualRow);
        }

        private HexBytePosition GetHexBytePositionInfo(Point p, bool forSelection = false)
        {
            int iX = (int)Math.Floor((p.X - _recHex.X) / _cw);
            long iY = (long)Math.Floor((p.Y - _recHex.Y) / _ch);
            long length = _byteProvider.Length;

            int col;
            int byteCharacterPos;
            if (forSelection && iX >= _iHexMaxHBytes * 3 - 1)
            {
                col = _iHexMaxHBytes;
                byteCharacterPos = 0;
            }
            else
            {
                iX = Math.Clamp(iX, 0, _iHexMaxHBytes * 3 - 1);
                col = iX / 3;
                byteCharacterPos = Math.Min(iX % 3, 1);
            }

            long logicalRow = ResolveLogicalRowForScreenRow(iY);
            long bytePos = Math.Min(length, logicalRow * _iHexMaxHBytes + col);
            if (bytePos == length)
                byteCharacterPos = 0;

            return bytePos < 0 ? new HexBytePosition(0, 0) : new HexBytePosition(bytePos, byteCharacterPos);
        }

        private HexBytePosition GetStringBytePositionInfo(Point p, bool forSelection = false)
        {
            int iX = (int)Math.Floor((p.X - _recStringView.X) / _cw);
            long iY = (long)Math.Floor((p.Y - _recStringView.Y) / _ch);
            int maxCol = forSelection ? _iHexMaxHBytes : _iHexMaxHBytes - 1;
            iX = Math.Clamp(iX, 0, maxCol);

            long logicalRow = ResolveLogicalRowForScreenRow(iY);
            long bytePos = Math.Min(_byteProvider.Length, logicalRow * _iHexMaxHBytes + iX);
            return bytePos < 0 ? new HexBytePosition(0, 0) : new HexBytePosition(bytePos, 0);
        }

        #endregion

        #region Context menu

        private MenuItem _cutMenuItem;
        private MenuItem _copyMenuItem;
        private MenuItem _pasteMenuItem;
        private MenuItem _selectAllMenuItem;
        private MenuItem _findMenuItem;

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
            _findMenuItem = new MenuItem { Header = "Find...", InputGestureText = "Ctrl+F" };
            _findMenuItem.Click += (_, _) => FocusSearchBox();

            var menu = new ContextMenu();
            menu.Items.Add(_cutMenuItem);
            menu.Items.Add(_copyMenuItem);
            menu.Items.Add(_pasteMenuItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(_selectAllMenuItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(_findMenuItem);
            return menu;
        }

        private void HexBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (IsDescendantOf(e.OriginalSource, _searchTextBox))
                return;

            if (_byteProvider == null || IsFromChildChrome(e.OriginalSource))
            {
                e.Handled = true;
                return;
            }

            _cutMenuItem.IsEnabled = CanCut();
            _copyMenuItem.IsEnabled = CanCopy();
            _pasteMenuItem.IsEnabled = CanPaste();
            _selectAllMenuItem.IsEnabled = CanSelectAll();
            _findMenuItem.IsEnabled = IsEnabled;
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
            string text = _mode == InputMode.Hex
                ? (_hexCasing == HexCasing.Lower ? Convert.ToHexStringLower(buffer) : Convert.ToHexString(buffer))
                : Encoding.ASCII.GetString(buffer);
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

            long pos = _bytePos;
            long deleteLen = Math.Min(_selectionLength, _byteProvider.Length - pos);
            if (deleteLen > 0)
                _byteProvider.DeleteBytes(pos, deleteLen);

            SetPosition(Math.Min(pos, _byteProvider.Length), 0);
            ReleaseSelection();
            UpdateScrollSize();
            ScrollByteIntoView();
            UpdateCaret();
            InvalidateVisual();
        }

        public bool CanCut()
        {
            if (ReadOnly || !IsEnabled || _byteProvider == null)
                return false;
            return _selectionLength >= 1 && _byteProvider.SupportsDeleteBytes();
        }

        private bool CanModifyForPaste()
        {
            if (ReadOnly || !IsEnabled)
                return false;
            if (_byteProvider == null || !_byteProvider.SupportsInsertBytes())
                return false;
            if (!_byteProvider.SupportsDeleteBytes() && _selectionLength > 0)
                return false;
            return true;
        }

        /// <summary>
        /// Replaces the selection with the clipboard. Raw bytes from a hex box are used as-is; in the hex view a hex
        /// string (with or without spaces) is parsed as bytes; anything else is inserted as ASCII.
        /// </summary>
        public void Paste()
        {
            if (!CanModifyForPaste())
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
                if (text.Length > 0)
                {
                    if (_mode == InputMode.Hex)
                    {
                        string compact = WhitespaceRegex().Replace(text, "");
                        if (compact.Length > 0 && compact.Length % 2 == 0 && !InvalidHexCharRegex().IsMatch(compact))
                        {
                            try
                            {
                                buffer = Convert.FromHexString(compact);
                            }
                            catch (FormatException)
                            {
                                buffer = null;
                            }
                        }
                    }
                    buffer ??= Encoding.ASCII.GetBytes(text);
                }
            }
            if (buffer == null || buffer.Length == 0)
                return;

            long pos = _bytePos;
            if (_selectionLength > 0)
                _byteProvider.DeleteBytes(pos, Math.Min(_selectionLength, _byteProvider.Length - pos));

            _byteProvider.InsertBytes(pos, buffer);
            SetPosition(pos + buffer.Length, 0);

            ReleaseSelection();
            UpdateScrollSize();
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
                        if (stream.CanSeek)
                            stream.Position = 0;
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
            if (!CanModifyForPaste())
                return false;

            IDataObject data = GetClipboardData();
            return data != null && (data.GetDataPresent(BinaryDataCopyFormat) || data.GetDataPresent(DataFormats.UnicodeText, true));
        }

        public bool CanPasteHex()
        {
            if (!CanModifyForPaste())
                return false;

            IDataObject data = GetClipboardData();
            return data != null && data.GetDataPresent(DataFormats.UnicodeText, true)
                && ConvertHexToBytes(data.GetData(DataFormats.UnicodeText, true) as string) != null;
        }

        /// <summary>Replaces the selection with the clipboard's space-separated hex text ("0A 0B").</summary>
        public void PasteHex()
        {
            if (!CanModifyForPaste())
                return;

            IDataObject data = GetClipboardData();
            if (data == null || !data.GetDataPresent(DataFormats.UnicodeText, true))
                return;

            byte[] buffer = ConvertHexToBytes(data.GetData(DataFormats.UnicodeText, true) as string);
            if (buffer == null || buffer.Length == 0)
                return;

            long pos = _bytePos;
            if (_selectionLength > 0)
                _byteProvider.DeleteBytes(pos, Math.Min(_selectionLength, _byteProvider.Length - pos));

            _byteProvider.InsertBytes(pos, buffer);
            SetPosition(pos + buffer.Length, 0);

            ReleaseSelection();
            UpdateScrollSize();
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

        /// <summary>Parses whitespace-separated hex ("0A 0B"). Returns null if empty or any part is not a byte.</summary>
        internal static byte[] ConvertHexToBytes(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return null;
            string[] parts = hex.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return null;
            var bytes = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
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
            ArgumentNullException.ThrowIfNull(options);
            if (_byteProvider == null)
                return -1;

            long startIndex = Math.Max(0, SelectionStart + SelectionLength);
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
                    Volatile.Write(ref _findingPos, pos);
                    continue;
                }

                match++;

                if (match == buffer1Length)
                {
                    long bytePos = pos - buffer1Length + 1;
                    Select(bytePos, buffer1Length);
                    ScrollByteIntoView(_bytePos + Math.Max(0, _selectionLength - 1));
                    ScrollByteIntoView(_bytePos);
                    return bytePos;
                }
            }

            return -1;
        }

        /// <summary>Aborts a running <see cref="Find"/>.</summary>
        public void AbortFind() => _abortFind = true;

        /// <summary>The position <see cref="Find"/> has reached.</summary>
        public long CurrentFindingPosition => Volatile.Read(ref _findingPos);

        #endregion
    }
}
