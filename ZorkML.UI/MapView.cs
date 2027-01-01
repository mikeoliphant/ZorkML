using System.Numerics;
using UILayout;
using UILayout.Windowing;

namespace ZorkML.UI
{
    /// <summary>
    /// Draws the map learned from play (<see cref="MapSnapshot"/>): a box for each room the player has been in, and a line
    /// for each way they've taken. It keeps the current room, which is highlighted, in the middle. Dragging the background
    /// looks around, until the player moves or double-clicks it. A double click on a room goes there. Dragging one moves it, and pins it
    /// there; a pinned room has a pin in its corner, and a click on that un-pins it. A right click has a menu for the same.
    /// The mouse wheel zooms, in steps, and so do two fingers; zoomed far out, only the current room has its name on the map.
    /// </summary>
    /// <remarks>
    /// A line leaves a room on the side the player left by, and goes straight that way at first, so it shows the direction even
    /// where the rooms' places on the grid don't match it. Ways that aren't compass directions, such as up or "enter shack", have a dotted line between
    /// the middles of the rooms. Places that look alike share a box, drawn as a stack.
    /// A short line that ends in nothing is an exit that the player hasn't taken; a small arrow above or below a room is one that goes up or down.
    /// A small box in a room's corner means that the player left things there; the tooltip says which, or on a touch screen the menu.
    /// </remarks>
    public class MapView : UIElement
    {
        // All sizes are for the normal zoom, but for those of a drag.

        private const float BoxWidth = 104;
        private const float BoxHeight = 40;

        // from one place on the grid to the next
        private const float StepX = 140;
        private const float StepY = 76;

        private const float TextMargin = 5;
        private const int MaxTextLines = 2;

        private const float PathWidth = 2;
        private const float DotSpacing = 6;
        private const float MinDotSpacing = 4;

        // how far a line goes straight out of a room, across and down. For an exit that hasn't been taken, that's all of it
        private const float ExitLength = 12;
        private const float DiagonalExitLength = 9;

        // the arrow for one that goes up or down
        private const float ArrowDistance = 4;

        // the pin's square in a box's top right corner
        private const float PinSize = 13;

        // from the edges of a box to a mark in its corner
        private const float MarkMargin = 3;

        // what's in a room can be a lot for one line of a tooltip
        private const int MaxThingsLineLength = 60;

        // how far the boxes of a stack are apart, and how many show behind the first
        private const float StackStep = 4;
        private const int StackDepth = 2;

        // how far a press moves before it's a drag and not a click
        private const float DragStart = 4;
        private const float TouchDragStart = 12;

        // how long a finger holds a room before it can move it
        private const int HoldTime = 400;

        // around the map when all of it is shown
        private const float WholeMapMargin = 12;

        // a notch of the mouse wheel. A trackpad has smaller ones
        private const int WheelNotch = 120;

        /// <summary>A picture that marks a room, for the normal zoom, for the largest, and for when there's no space for names.</summary>
        private readonly record struct Mark(UIImage Normal, UIImage Large, UIImage Small);

        private readonly record struct Box(MapRoom Room, List<string> Lines);

        /// <param name="Font">For the names of the rooms. Null if they wouldn't be readable.</param>
        private readonly record struct ZoomStep(float Zoom, UIFont? Font);

        // from small to large. The fonts are pictures of a set size, so the zoom only has steps that go with one
        private readonly ZoomStep[] zoomSteps;
        private ZoomStep zoom;

        // for the name of the current room when the others have none
        private readonly UIFont labelFont;

        private readonly Mark pinMark;
        private readonly Mark thingsMark;
        private readonly Mark upMark;
        private readonly Mark downMark;

        private int wheel;

        // closer together than this, two fingers don't zoom any further
        private const float MinPinchDistance = 30;

        // what's pressing on the map, by its touch ID, and where: the mouse, or up to two fingers
        private readonly Dictionary<int, Vector2> fingers = [];

        // from the second finger until all are lifted: no tap, and no room is moved
        private bool isPinch;

        private MapSnapshot map = MapSnapshot.Empty;
        private Dictionary<ushort, Box> boxes = [];

        // what's in the middle of the view, in units from the grid's origin
        private Vector2 center;

        private Vector2 lastDragPosition;

        // the room pressed on, and where; while it's dragged, the rooms that move with it, and how far
        private ushort? pressedRoom;
        private Vector2 pressPosition;
        private long pressTime;
        private bool isPinPressed;

        // the map was dragged, by more than a finger trembles: letting go opens no menu
        private bool hasLookedAround;

        // a second click on a pin is still about the pin
        private ushort? unpinnedRoom;

        // the room that the right button was pressed on
        private ushort? rightPressedRoom;

        private HashSet<ushort> dragged = [];
        private Vector2 dragOffset;

        public MapView()
        {
            UITheme theme = Layout.Current.Theme;

            labelFont = theme.SmallFont;

            pinMark = FindMark("MapPin", "MapDot");
            thingsMark = FindMark("MapThings", "MapDot");
            upMark = FindMark("MapUp", "MapUpSmall");
            downMark = FindMark("MapDown", "MapDownSmall");

            zoomSteps =
            [
                new ZoomStep(0.25f, null),
                new ZoomStep(0.35f, null),
                new ZoomStep(0.5f, null),
                new ZoomStep(0.75f, Layout.Current.GetFont("SmallMapFont")),
                new ZoomStep(1, theme.SmallFont),
                new ZoomStep(1.5f, theme.Font),
            ];

            zoom = StepAt(1);

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            BackgroundColor = theme.Background;
            ClipToBounds = true;
        }

        /// <summary>The player dragged a room this many places across and down. Without this, rooms can't be dragged, and dragging
        /// one looks around too.</summary>
        public Action<ushort, int, int>? RoomMoved { get; set; }

        /// <summary>For a finger: a room is only moved when it was held for a moment first. Otherwise dragging looks around, also from a
        /// room: a small map is full of them. Holding it, or the background, and letting go opens the menu that a right click does.</summary>
        public bool HoldsToMove { get; set; }

        /// <summary>The player double-clicked a room, to go there. Not the one they're in.</summary>
        public Action<MapRoom>? RoomChosen { get; set; }

        /// <summary>The player un-pinned a room.</summary>
        public Action<ushort>? RoomUnpinned { get; set; }

        /// <summary>How large the map is drawn: 1 is the normal size. Set to anything, it's the nearest of a few steps.</summary>
        public float Zoom
        {
            get => zoom.Zoom;
            set => SetZoom(StepAt(value));
        }

        /// <summary>The player zoomed.</summary>
        public Action<float>? ZoomChanged { get; set; }

        private static Mark FindMark(string name, string smallName) =>
            new(Layout.Current.GetImage(name), Layout.Current.GetImage(name + "Large"), Layout.Current.GetImage(smallName));

        private ZoomStep StepAt(float wanted) => zoomSteps.MinBy(step => Math.Abs(step.Zoom - wanted));

        /// <summary>Any zoom between the steps, while the fingers move. The names are those of the step below, so they fit.</summary>
        private ZoomStep Between(float wanted)
        {
            float allowed = Math.Clamp(wanted, zoomSteps[0].Zoom, zoomSteps[^1].Zoom);

            return new ZoomStep(allowed, zoomSteps.Last(step => step.Zoom <= allowed).Font);
        }

        private void SetZoom(ZoomStep step)
        {
            zoom = step;

            FillBoxes();
            InvalidateVisual();
        }

        /// <summary>Zooms by one step, or not if there's none left.</summary>
        /// <param name="direction">1 for larger, and -1 for smaller.</param>
        /// <param name="position">What stays where it is on the screen.</param>
        private void ZoomBy(int direction, Vector2 position)
        {
            int next = Array.IndexOf(zoomSteps, zoom) + direction;

            if (next < 0 || next >= zoomSteps.Length)
            {
                return;
            }

            ZoomAround(zoomSteps[next], position, position);

            ZoomChanged?.Invoke(zoom.Zoom);
        }

        /// <summary>Zooms, and brings what's at one place on the screen to another.</summary>
        private void ZoomAround(ZoomStep step, Vector2 from, Vector2 to)
        {
            Vector2 there = center + (from - ContentBounds.Center) / zoom.Zoom;

            SetZoom(step);

            center = there - (to - ContentBounds.Center) / zoom.Zoom;
        }

        /// <summary>One of two fingers moved: what's between them stays there.</summary>
        private void Pinch(int finger, Vector2 position)
        {
            (Vector2 middleBefore, float distanceBefore) = MeasureFingers();

            fingers[finger] = position;

            (Vector2 middle, float distance) = MeasureFingers();

            ZoomAround(Between(zoom.Zoom * distance / distanceBefore), middleBefore, middle);
        }

        private (Vector2 Middle, float Distance) MeasureFingers()
        {
            Vector2[] places = [.. fingers.Values];

            return ((places[0] + places[1]) / 2, Math.Max(MinPinchDistance, Vector2.Distance(places[0], places[1])));
        }

        /// <summary>One of two fingers is lifted: goes to the nearest step. The other can go on looking around.</summary>
        private void EndPinch(int finger)
        {
            (Vector2 middle, _) = MeasureFingers();

            ZoomAround(StepAt(zoom.Zoom), middle, middle);

            fingers.Remove(finger);
            lastDragPosition = fingers.Values.Single();

            ZoomChanged?.Invoke(zoom.Zoom);
        }

        /// <summary>
        /// Shows all rooms, as large as they fit, but not larger than normal. If they don't fit at all, the middle of the map is shown.
        /// </summary>
        private void ShowWholeMap()
        {
            if (map.Rooms.Count == 0)
            {
                return;
            }

            Vector2 first = new(map.Rooms.Min(room => room.X) * StepX, map.Rooms.Min(room => room.Y) * StepY);
            Vector2 last = new(map.Rooms.Max(room => room.X) * StepX, map.Rooms.Max(room => room.Y) * StepY);

            Vector2 size = last - first + new Vector2(BoxWidth, BoxHeight);

            bool fits(ZoomStep step) => size.X * step.Zoom + WholeMapMargin * 2 <= ContentBounds.Width &&
                                        size.Y * step.Zoom + WholeMapMargin * 2 <= ContentBounds.Height;

            center = (first + last) / 2;

            SetZoom(zoomSteps.LastOrDefault(step => step.Zoom <= 1 && fits(step), zoomSteps[0]));

            ZoomChanged?.Invoke(zoom.Zoom);
        }

        private void FillBoxes() => boxes = map.Rooms.ToDictionary(room => room.Id, room => new Box(room, WrapName(room.Name)));

        /// <summary>
        /// Shows a new state of the map. If the player has moved, it goes to the current room; if only the current room's
        /// place has changed, the view follows, so that the room stays where it is on the screen.
        /// </summary>
        public void SetMap(MapSnapshot newMap)
        {
            if (ReferenceEquals(newMap, map))
            {
                return;
            }

            Vector2? before = CurrentPosition;
            ushort? roomBefore = map.Current;

            map = newMap;

            FillBoxes();

            // the room may turn out to look like another, and share its box
            if (pressedRoom is ushort pressed && !boxes.ContainsKey(pressed))
            {
                StopDragging();
            }

            // rooms may have come in between, or changed how they connect
            if (dragged.Count > 0)
            {
                dragged = map.MovesWith(pressedRoom!.Value);
            }

            if (map.Current != roomBefore)
            {
                CenterOnCurrent();
            }
            else if (before is Vector2 from && CurrentPosition is Vector2 to && !isDropping)
            {
                center += to - from;
            }

            InvalidateVisual();
        }

        // the player has just put a room somewhere: the view stays, even if it's the current one
        private bool isDropping;

        private Vector2? CurrentPosition =>
            map.Current is ushort current && boxes.TryGetValue(current, out Box box) ? PositionOf(box.Room) : null;

        /// <summary>The middle of a room's box, in units from the grid's origin.</summary>
        private static Vector2 PositionOf(MapRoom room) => new(room.X * StepX, room.Y * StepY);

        private void CenterOnCurrent()
        {
            if (CurrentPosition is Vector2 position)
            {
                center = position;
            }

            InvalidateVisual();
        }

        public override string GetToolTip()
        {
            if (RoomAt(Layout.Current.InputManager.MousePosition) is not MapRoom room)
            {
                return ToolTip;
            }

            string name = room.HasLookalikes ? $"{room.Name}: there may be more than one like this" : room.Name;

            string text = room.IsPinned
                ? $"{name} (double-click to go there, click the pin to un-pin)"
                : $"{name} (double-click to go there, drag to move and pin)";

            return string.Join('\n', ThingsLines(room).Prepend(text));
        }

        /// <summary>What the player left in a room, as lines of text. None if there's nothing.</summary>
        private static List<string> ThingsLines(MapRoom room)
        {
            List<string> lines = [];

            foreach (string thing in room.Things ?? [])
            {
                if (lines.Count == 0)
                {
                    lines.Add($"Left here: {thing}");
                }
                else if (lines[^1].Length + thing.Length < MaxThingsLineLength)
                {
                    lines[^1] += $", {thing}";
                }
                else
                {
                    lines[^1] += ",";
                    lines.Add(thing);
                }
            }

            return lines;
        }

        public override bool HandleMouseWheel(int delta)
        {
            // what's being dragged stays under the mouse
            if (fingers.Count > 0)
            {
                return true;
            }

            // the other way: what's left of a notch doesn't count any more
            if (Math.Sign(delta) != Math.Sign(wheel))
            {
                wheel = 0;
            }

            wheel += delta;

            while (Math.Abs(wheel) >= WheelNotch)
            {
                int direction = Math.Sign(wheel);

                wheel -= direction * WheelNotch;

                ZoomBy(direction, Layout.Current.InputManager.MousePosition);
            }

            return true;
        }

        public override bool HandleTouch(in Touch touch)
        {
            if (touch.TouchState == ETouchState.Pressed && fingers.Count > 0)
            {
                // a third finger does nothing
                if (fingers.Count == 1)
                {
                    CaptureTouch(touch);

                    fingers[touch.TouchID] = touch.Position;
                    isPinch = true;

                    StopDragging();
                }

                return true;
            }

            if (isPinch)
            {
                HandlePinchTouch(touch);

                return true;
            }

            // seen for every touch state, so it can count the taps
            bool isDoubleTap = IsDoubleTap(touch, this);

            switch (touch.TouchState)
            {
                case ETouchState.Pressed:
                    CaptureTouch(touch);

                    fingers[touch.TouchID] = touch.Position;

                    MapRoom? room = RoomMoved != null ? RoomAt(touch.Position) : null;

                    pressedRoom = room?.Id;
                    isPinPressed = !HoldsToMove && zoom.Font != null && room is { IsPinned: true } && PinBounds(room, Offset).Contains(touch.Position);
                    pressPosition = touch.Position;
                    pressTime = Environment.TickCount64;
                    hasLookedAround = false;
                    lastDragPosition = touch.Position;
                    break;

                case ETouchState.Moved:
                    if (fingers.ContainsKey(touch.TouchID))
                    {
                        fingers[touch.TouchID] = touch.Position;

                        Drag(touch.Position);
                    }
                    break;

                case ETouchState.Released:
                    if (fingers.Remove(touch.TouchID))
                    {
                        ReleaseTouch(touch.TouchID);

                        Release(isDoubleTap);
                    }
                    break;

                case ETouchState.Invalid:
                    // the press was lost: nothing is moved
                    if (fingers.Remove(touch.TouchID))
                    {
                        ReleaseTouch(touch.TouchID);
                    }

                    StopDragging();
                    break;
            }

            return true;
        }

        /// <summary>Handles what the fingers do once there have been two, until all are lifted.</summary>
        private void HandlePinchTouch(in Touch touch)
        {
            if (!fingers.ContainsKey(touch.TouchID))
            {
                return;
            }

            switch (touch.TouchState)
            {
                case ETouchState.Moved:
                    if (fingers.Count == 2)
                    {
                        Pinch(touch.TouchID, touch.Position);
                    }
                    else
                    {
                        fingers[touch.TouchID] = touch.Position;

                        Drag(touch.Position);
                    }
                    break;

                case ETouchState.Released:
                case ETouchState.Invalid:
                    ReleaseTouch(touch.TouchID);

                    if (fingers.Count == 2)
                    {
                        EndPinch(touch.TouchID);
                    }
                    else
                    {
                        fingers.Remove(touch.TouchID);
                        isPinch = false;
                    }
                    break;
            }
        }

        private void Drag(Vector2 position)
        {
            if (pressedRoom is not ushort room)
            {
                center -= (position - lastDragPosition) / zoom.Zoom;
                lastDragPosition = position;
                hasLookedAround |= Vector2.Distance(position, pressPosition) >= TouchDragStart;

                InvalidateVisual();

                return;
            }

            dragOffset = position - pressPosition;

            if (dragged.Count == 0 && dragOffset.Length() >= (HoldsToMove ? TouchDragStart : DragStart))
            {
                if (HoldsToMove && Environment.TickCount64 - pressTime < HoldTime)
                {
                    // it's for looking around
                    pressedRoom = null;

                    Drag(position);

                    return;
                }

                dragged = map.MovesWith(room);
            }

            if (dragged.Count > 0)
            {
                InvalidateVisual();
            }
        }

        private void Release(bool isDoubleTap)
        {
            if (pressedRoom is not ushort room)
            {
                if (HoldsToMove && !hasLookedAround && map.Rooms.Count > 0 && Environment.TickCount64 - pressTime >= HoldTime)
                {
                    ShowMapMenu(pressPosition);
                }
                else if (isDoubleTap)
                {
                    CenterOnCurrent();
                }

                return;
            }

            bool wasDragged = dragged.Count > 0;
            (int dx, int dy) = DropSteps;

            StopDragging();

            if (wasDragged)
            {
                // dropped where it was, it's left as it was
                if ((dx, dy) != (0, 0))
                {
                    isDropping = true;
                    RoomMoved?.Invoke(room, dx, dy);
                    isDropping = false;
                }

                return;
            }

            ushort? justUnpinned = unpinnedRoom;

            unpinnedRoom = null;

            MapRoom pressed = boxes[room].Room;

            if (HoldsToMove && Environment.TickCount64 - pressTime >= HoldTime)
            {
                ShowMenu(pressed, pressPosition);
            }
            else if (pressed.IsPinned && isPinPressed)
            {
                unpinnedRoom = room;

                RoomUnpinned?.Invoke(room);
            }
            else if (isDoubleTap && justUnpinned != room && room != map.Current)
            {
                RoomChosen?.Invoke(pressed);
            }
        }

        /// <summary>A right click has a menu: for the room, if it's pressed and let go on the same one, or for the map.</summary>
        public override bool HandleSecondaryButton(MouseButton button, ETouchState state, in Vector2 position)
        {
            if (button != MouseButton.Right)
            {
                return base.HandleSecondaryButton(button, state, position);
            }

            // not where something else is in front
            bool isOver = IsMouseOver && ContentBounds.Contains(position);
            MapRoom? room = isOver ? RoomAt(position) : null;

            if (state == ETouchState.Pressed)
            {
                rightPressedRoom = room?.Id;

                return isOver;
            }

            if (state != ETouchState.Released || !isOver || room?.Id != rightPressedRoom || pressedRoom != null)
            {
                return true;
            }

            if (room != null)
            {
                ShowMenu(room, position);
            }
            else if (map.Rooms.Count > 0)
            {
                ShowMapMenu(position);
            }

            return true;
        }

        /// <summary>Shows what can be done with the map itself.</summary>
        private void ShowMapMenu(Vector2 position)
        {
            List<MenuItem> items = [new ContextMenuItem { Text = "Show Whole Map", AfterCloseAction = ShowWholeMap }];

            if (zoom.Zoom != 1)
            {
                items.Add(new ContextMenuItem { Text = "Normal Size", AfterCloseAction = ShowNormalSize });
            }

            Layout.Current.ShowPopup(new Menu(items), position);
        }

        private void ShowNormalSize()
        {
            SetZoom(StepAt(1));
            CenterOnCurrent();

            ZoomChanged?.Invoke(zoom.Zoom);
        }

        /// <summary>Shows what can be done with a room, if it's anything. Without a mouse, also what's in it, as there are no tooltips.</summary>
        private void ShowMenu(MapRoom room, Vector2 position)
        {
            List<MenuItem> items = HoldsToMove ? [.. ThingsLines(room).Select(line => new ContextMenuItem { Text = line })] : [];

            // places that look alike can't be told apart
            if (RoomChosen != null && room.Id != map.Current && !room.HasLookalikes)
            {
                items.Add(new ContextMenuItem { Text = "Go To", AfterCloseAction = () => RoomChosen(room) });
            }

            if (RoomUnpinned != null && room.IsPinned)
            {
                items.Add(new ContextMenuItem { Text = "Un-Pin", AfterCloseAction = () => RoomUnpinned(room.Id) });
            }

            if (items.Count > 0)
            {
                Layout.Current.ShowPopup(new Menu(items), position);
            }
        }

        private void StopDragging()
        {
            pressedRoom = null;
            dragged = [];
            dragOffset = Vector2.Zero;

            InvalidateVisual();
        }

        /// <summary>How many places the dragged rooms would move, dropped now.</summary>
        private (int X, int Y) DropSteps =>
            ((int)MathF.Round(dragOffset.X / (StepX * zoom.Zoom)), (int)MathF.Round(dragOffset.Y / (StepY * zoom.Zoom)));

        private MapRoom? RoomAt(Vector2 position)
        {
            if (!ContentBounds.Contains(position))
            {
                return null;
            }

            Vector2 offset = Offset;

            return map.Rooms.FirstOrDefault(room => BoundsOf(PlaceOf(room, offset)).Contains(position));
        }

        /// <summary>A room's box, in whole units: they're not blurred, and all of one size.</summary>
        private RectF BoundsOf(Vector2 middle)
        {
            float width = MathF.Round(BoxWidth * zoom.Zoom);
            float height = MathF.Round(BoxHeight * zoom.Zoom);

            return new RectF(MathF.Round(middle.X - width / 2), MathF.Round(middle.Y - height / 2), width, height);
        }

        private RectF PinBounds(MapRoom room, Vector2 offset)
        {
            RectF box = BoundsOf(PlaceOf(room, offset));

            float size = PinSize * Math.Max(zoom.Zoom, 1);

            return new RectF(box.Right - size, box.Y, size, size);
        }

        /// <summary>The middle of a room's box on the screen, when it isn't dragged.</summary>
        private Vector2 PlaceOf(MapRoom room, Vector2 offset) => PositionOf(room) * zoom.Zoom + offset;

        /// <summary>From the grid's origin to where it's drawn: in whole units, so that text stays sharp while dragging.</summary>
        private Vector2 Offset
        {
            get
            {
                Vector2 offset = ContentBounds.Center - center * zoom.Zoom;

                return new Vector2(MathF.Round(offset.X), MathF.Round(offset.Y));
            }
        }

        /// <summary>The middle of a room's box as it's drawn: under the mouse while it's dragged.</summary>
        private Vector2 DrawnPosition(MapRoom room, Vector2 offset)
        {
            Vector2 position = PlaceOf(room, offset);

            return dragged.Contains(room.Id) ? position + dragOffset : position;
        }

        protected override void DrawContents()
        {
            base.DrawContents();

            Vector2 offset = Offset;

            // the boxes cover the lines that pass behind them
            foreach (MapPath path in map.Paths)
            {
                DrawPath(path, offset);
            }

            foreach (MapExit exit in map.Exits)
            {
                DrawExit(exit, offset);
            }

            foreach (Box box in boxes.Values.Where(box => !dragged.Contains(box.Room.Id)))
            {
                DrawBox(box, offset);
            }

            // over the boxes around it
            if (zoom.Font == null && map.Current is ushort current && boxes.TryGetValue(current, out Box currentBox))
            {
                DrawLabel(currentBox.Room, offset);
            }

            if (dragged.Count == 0)
            {
                return;
            }

            // where the room would land, and what's dragged over everything else
            (int dx, int dy) = DropSteps;

            DrawOutline(BoundsOf(PlaceOf(boxes[pressedRoom!.Value].Room, offset) + new Vector2(dx * StepX, dy * StepY) * zoom.Zoom),
                Layout.Current.Theme.Accent);

            foreach (Box box in boxes.Values.Where(box => dragged.Contains(box.Room.Id)))
            {
                DrawBox(box, offset);
            }
        }

        private void DrawPath(MapPath path, Vector2 offset)
        {
            bool isDotted = path.FromSide == null && path.ToSide == null;

            Vector2 from = DrawWayOut(boxes[path.From].Room, path.FromSide, offset);
            Vector2 to = DrawWayOut(boxes[path.To].Room, path.ToSide, offset);

            DrawLine(from, to, isDotted ? Math.Max(DotSpacing * zoom.Zoom, MinDotSpacing) : 1);
        }

        /// <summary>Draws the start of a way that the player hasn't taken.</summary>
        private void DrawExit(MapExit exit, Vector2 offset)
        {
            if (exit.Side is not MapStep side)
            {
                return;
            }

            DrawWayOut(boxes[exit.Room].Room, side, offset);
        }

        /// <summary>Draws the first bit of a line, straight out of a room on one side.</summary>
        /// <returns>Where it ends. Without a side, that's the middle of the room, and nothing is drawn.</returns>
        private Vector2 DrawWayOut(MapRoom room, MapStep? side, Vector2 offset)
        {
            Vector2 from = DrawnPosition(room, offset) + SideOffset(side);

            if (side is not MapStep step)
            {
                return from;
            }

            float length = step.IsDiagonal() ? DiagonalExitLength : ExitLength;

            // the rest of a stack is in the way
            if (room.HasLookalikes && step.X >= 0 && step.Y >= 0)
            {
                length += StackDepth * StackStep;
            }

            Vector2 to = from + new Vector2(step.X, step.Y) * length * zoom.Zoom;

            DrawLine(from, to, 1);

            return to;
        }

        /// <summary>From the middle of a box to where lines leave it on a side: the middle of an edge, or a corner.</summary>
        private Vector2 SideOffset(MapStep? side) =>
            side is MapStep step ? new Vector2(step.X * BoxWidth / 2, step.Y * BoxHeight / 2) * zoom.Zoom : Vector2.Zero;

        // UILayout has no lines at an angle that respect clipping, so they're drawn as dots, touching or apart
        private void DrawLine(Vector2 from, Vector2 to, float spacing)
        {
            float width = Math.Max(1, MathF.Round(PathWidth * zoom.Zoom));

            RectF area = new(Math.Min(from.X, to.X) - width, Math.Min(from.Y, to.Y) - width,
                Math.Abs(from.X - to.X) + width * 2, Math.Abs(from.Y - to.Y) + width * 2);

            if (!area.Intersects(ContentBounds))
            {
                return;
            }

            GraphicsContext2D graphics = Layout.Current.GraphicsContext;
            UIColor pathColor = Layout.Current.Theme.MutedText;

            // the dots of a thin line are moved to whole pixels, which must leave no gaps in a solid one
            if (width == 1 && spacing <= 1)
            {
                spacing = 0.5f;
            }

            int count = Math.Max(1, (int)(Vector2.Distance(from, to) / spacing));

            for (int i = 0; i <= count; i++)
            {
                Vector2 at = Vector2.Lerp(from, to, (float)i / count);

                Vector2 corner = at - new Vector2(width / 2);

                // so thin, it could fall between two pixels, and not show
                if (width == 1)
                {
                    // halfway between two, always to the same one
                    corner = new Vector2(MathF.Floor(corner.X + 0.4f), MathF.Floor(corner.Y + 0.4f));
                }

                graphics.DrawRectangle(new RectF(corner.X, corner.Y, width, width), pathColor);
            }
        }

        private void DrawBox(Box box, Vector2 offset)
        {
            Vector2 middle = DrawnPosition(box.Room, offset);
            RectF bounds = BoundsOf(middle);

            if (!bounds.Intersects(ContentBounds))
            {
                return;
            }

            GraphicsContext2D graphics = Layout.Current.GraphicsContext;
            UITheme theme = Layout.Current.Theme;

            bool isCurrent = box.Room.Id == map.Current;
            float border = isCurrent ? 2 : 1;
            float stackStep = MathF.Round(StackStep * zoom.Zoom);

            for (int i = box.Room.HasLookalikes ? StackDepth : 0; i > 0; i--)
            {
                RectF behind = new(bounds.X + i * stackStep, bounds.Y + i * stackStep, bounds.Width, bounds.Height);

                graphics.DrawRectangle(behind, theme.Surface);
                DrawOutline(behind, theme.MutedText);
            }

            graphics.DrawRectangle(bounds, isCurrent ? theme.Accent : theme.Border);
            graphics.DrawRectangle(new RectF(bounds.X + border, bounds.Y + border, bounds.Width - border * 2,
                bounds.Height - border * 2), isCurrent ? theme.Active : theme.Surface);

            if (zoom.Font is UIFont font)
            {
                font.MeasureString("Ag", out _, out float lineHeight);

                float y = middle.Y - box.Lines.Count * lineHeight / 2;

                foreach (string line in box.Lines)
                {
                    font.MeasureString(line, out float width, out _);

                    graphics.DrawText(line, font, MathF.Round(middle.X - width / 2), MathF.Round(y), theme.Text);

                    y += lineHeight;
                }
            }

            foreach (MapExit exit in map.Exits.Where(exit => exit.Room == box.Room.Id && exit.Side == null))
            {
                DrawArrow(bounds, exit.IsUp, box.Room.HasLookalikes);
            }

            if (box.Room.Things != null)
            {
                DrawCornerMark(thingsMark, bounds, isRight: false, theme.Text);
            }

            if (box.Room.IsPinned)
            {
                DrawCornerMark(pinMark, bounds, isRight: true, theme.Warning);
            }
        }

        /// <summary>A room's name above its box, for when there's no space in it.</summary>
        private void DrawLabel(MapRoom room, Vector2 offset)
        {
            const float marginX = 4;
            const float marginY = 1;
            const float distance = 3;

            GraphicsContext2D graphics = Layout.Current.GraphicsContext;
            UITheme theme = Layout.Current.Theme;

            RectF box = BoundsOf(DrawnPosition(room, offset));

            if (!box.Intersects(ContentBounds))
            {
                return;
            }

            labelFont.MeasureString(room.Name, out float width, out float height);

            RectF label = new(MathF.Round(box.Center.X - width / 2) - marginX, MathF.Round(box.Y - distance - height) - marginY * 2,
                MathF.Ceiling(width) + marginX * 2, MathF.Ceiling(height) + marginY * 2);

            graphics.DrawRectangle(label, theme.Background);
            DrawOutline(label, theme.Accent);

            graphics.DrawText(room.Name, labelFont, label.X + marginX, label.Y + marginY, theme.Text);
        }

        /// <summary>Draws a mark in the top left or top right corner of a box.</summary>
        private void DrawCornerMark(Mark mark, RectF box, bool isRight, UIColor color)
        {
            (UIImage image, float scale) = ImageFor(mark);

            // names need the space
            float margin = image == mark.Normal ? MarkMargin * scale : MarkMargin;

            float x = isRight ? box.Right - margin - image.LogicalWidth * scale : box.X + margin;

            DrawImage(image, x, box.Y + margin, scale, color);
        }

        /// <summary>A mark's picture for the zoom as it is, and how much smaller to draw it.</summary>
        private (UIImage Image, float Scale) ImageFor(Mark mark)
        {
            if (zoom.Font == null)
            {
                return (mark.Small, 1);
            }

            return zoom.Zoom > 1 ? (mark.Large, zoom.Zoom / zoomSteps[^1].Zoom) : (mark.Normal, zoom.Zoom);
        }

        private static void DrawImage(UIImage image, float x, float y, float scale, UIColor color)
        {
            RectF bounds = new(MathF.Round(x), MathF.Round(y), MathF.Round(image.LogicalWidth * scale), MathF.Round(image.LogicalHeight * scale));

            Layout.Current.GraphicsContext.DrawImage(image, new System.Drawing.Rectangle(0, 0, image.Width, image.Height), bounds, color);
        }

        /// <summary>A small arrow above a box or below it, between where the lines leave.</summary>
        private void DrawArrow(RectF box, bool isUp, bool isStack)
        {
            (UIImage image, float scale) = ImageFor(isUp ? upMark : downMark);

            float width = image.LogicalWidth * scale;
            float height = image.LogicalHeight * scale;
            float distance = MathF.Round(ArrowDistance * zoom.Zoom);
            float stack = isStack ? StackDepth * MathF.Round(StackStep * zoom.Zoom) : 0;

            float y = isUp ? box.Y - distance - height : box.Bottom + distance + stack;

            DrawImage(image, box.X + box.Width / 4 - width / 2, y, scale, Layout.Current.Theme.MutedText);
        }

        private static void DrawOutline(RectF bounds, UIColor color)
        {
            GraphicsContext2D graphics = Layout.Current.GraphicsContext;

            graphics.DrawRectangle(new RectF(bounds.X, bounds.Y, bounds.Width, 1), color);
            graphics.DrawRectangle(new RectF(bounds.X, bounds.Bottom - 1, bounds.Width, 1), color);
            graphics.DrawRectangle(new RectF(bounds.X, bounds.Y, 1, bounds.Height), color);
            graphics.DrawRectangle(new RectF(bounds.Right - 1, bounds.Y, 1, bounds.Height), color);
        }

        /// <summary>A room's name as lines that fit its box, with "..." if there's more. None if it isn't shown at this zoom.</summary>
        private List<string> WrapName(string name)
        {
            List<string> lines = [];

            if (zoom.Font == null)
            {
                return lines;
            }

            foreach (string word in name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (lines.Count > 0 && Fits($"{lines[^1]} {word}"))
                {
                    lines[^1] += $" {word}";
                }
                else
                {
                    lines.Add(word);
                }
            }

            if (lines.Count > MaxTextLines)
            {
                lines[MaxTextLines - 1] = string.Join(' ', lines.Skip(MaxTextLines - 1));
                lines.RemoveRange(MaxTextLines, lines.Count - MaxTextLines);
            }

            return lines.Select(Shorten).ToList();
        }

        private string Shorten(string line)
        {
            if (Fits(line))
            {
                return line;
            }

            int length = line.Length;

            while (length > 1 && !Fits(line[..length].TrimEnd() + "..."))
            {
                length--;
            }

            return line[..length].TrimEnd() + "...";
        }

        private bool Fits(string line)
        {
            zoom.Font!.MeasureString(line, out float width, out _);

            return width <= (BoxWidth - TextMargin * 2) * zoom.Zoom;
        }
    }
}
