using System.Numerics;
using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// Draws the map learned from play (<see cref="MapSnapshot"/>): a box for each room the player has been in, and a line
    /// for each way they've taken. It keeps the current room, which is highlighted, in the middle. Dragging the background
    /// looks around, until the player moves or double-clicks it. A double click on a room goes there. Dragging one moves it, and pins it
    /// there; a pinned room has a pin in its corner, and a click on that un-pins it. A right click has a menu for the same.
    /// </summary>
    /// <remarks>
    /// A line leaves a room on the side the player left by, and goes straight that way at first, so it shows the direction even
    /// where the rooms' places on the grid don't match it. Ways that aren't compass directions, such as up or "enter shack", have a dotted line between
    /// the middles of the rooms. Places that look alike share a box, drawn as a stack.
    /// A short line that ends in nothing is an exit that the player hasn't taken; a small arrow above or below a room is one that goes up or down.
    /// </remarks>
    public class MapView : UIElement
    {
        private const float BoxWidth = 104;
        private const float BoxHeight = 40;

        // from one place on the grid to the next
        private const float StepX = 140;
        private const float StepY = 76;

        private const float TextMargin = 5;
        private const int MaxTextLines = 2;

        private const float PathWidth = 2;
        private const float DotSpacing = 6;

        // how far a line goes straight out of a room, across and down. For an exit that hasn't been taken, that's all of it
        private const float ExitLength = 12;
        private const float DiagonalExitLength = 9;

        // the arrow for one that goes up or down
        private const int ArrowHeight = 5;
        private const float ArrowDistance = 4;

        // the pin's square in a box's top right corner
        private const float PinSize = 13;

        // how far the boxes of a stack are apart, and how many show behind the first
        private const float StackStep = 4;
        private const int StackDepth = 2;

        // how far a press moves before it's a drag and not a click
        private const float DragStart = 4;
        private const float TouchDragStart = 12;

        // how long a finger holds a room before it can move it
        private const int HoldTime = 400;

        private readonly record struct Box(MapRoom Room, List<string> Lines);

        private readonly UIFont font;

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

        // a second click on a pin is still about the pin
        private ushort? unpinnedRoom;

        private bool wasRightDown;
        private ushort? rightPressedRoom;

        private HashSet<ushort> dragged = [];
        private Vector2 dragOffset;

        public MapView()
        {
            UITheme theme = Layout.Current.Theme;

            font = theme.SmallFont;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            BackgroundColor = theme.Background;
            ClipToBounds = true;
        }

        /// <summary>The player dragged a room this many places across and down. Without this, rooms can't be dragged, and dragging
        /// one looks around too.</summary>
        public Action<ushort, int, int>? RoomMoved { get; set; }

        /// <summary>For a finger: a room is only moved when it was held for a moment first. Otherwise dragging looks around, also from a
        /// room: a small map is full of them. Holding it and letting go opens the menu that a right click does.</summary>
        public bool HoldsToMove { get; set; }

        /// <summary>The player double-clicked a room, to go there. Not the one they're in.</summary>
        public Action<MapRoom>? RoomChosen { get; set; }

        /// <summary>The player un-pinned a room.</summary>
        public Action<ushort>? RoomUnpinned { get; set; }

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
            boxes = map.Rooms.ToDictionary(room => room.Id, room => new Box(room, WrapName(room.Name)));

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

            return room.IsPinned
                ? $"{name} (double-click to go there, click the pin to un-pin)"
                : $"{name} (double-click to go there, drag to move and pin)";
        }

        public override bool HandleTouch(in Touch touch)
        {
            // seen for every touch state, so it can count the taps
            bool isDoubleTap = IsDoubleTap(touch, this);

            switch (touch.TouchState)
            {
                case ETouchState.Pressed:
                    CaptureTouch(touch);

                    MapRoom? room = RoomMoved != null ? RoomAt(touch.Position) : null;

                    pressedRoom = room?.Id;
                    isPinPressed = !HoldsToMove && room is { IsPinned: true } && PinBounds(room, Offset).Contains(touch.Position);
                    pressPosition = touch.Position;
                    pressTime = Environment.TickCount64;
                    lastDragPosition = touch.Position;
                    break;

                case ETouchState.Moved:
                    if (HaveTouchCapture)
                    {
                        Drag(touch.Position);
                    }
                    break;

                case ETouchState.Released:
                    if (HaveTouchCapture)
                    {
                        ReleaseTouch();

                        Release(isDoubleTap);
                    }
                    break;

                case ETouchState.Invalid:
                    // the press was lost: nothing is moved
                    if (HaveTouchCapture)
                    {
                        ReleaseTouch();
                    }

                    StopDragging();
                    break;
            }

            return true;
        }

        private void Drag(Vector2 position)
        {
            if (pressedRoom is not ushort room)
            {
                center -= position - lastDragPosition;
                lastDragPosition = position;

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
                if (isDoubleTap)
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

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            bool isDown = inputManager.IsMouseButtonDown(EMouseButton.Right);

            if (isDown == wasRightDown)
            {
                return;
            }

            wasRightDown = isDown;

            // not a room that something else is in front of
            MapRoom? room = IsMouseOver ? RoomAt(inputManager.MousePosition) : null;

            if (isDown)
            {
                rightPressedRoom = room?.Id;
            }
            else if (room != null && room.Id == rightPressedRoom && pressedRoom == null)
            {
                ShowMenu(room, inputManager.MousePosition);
            }
        }

        /// <summary>Shows what can be done with a room, if it's anything.</summary>
        private void ShowMenu(MapRoom room, Vector2 position)
        {
            List<MenuItem> items = [];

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
        private (int X, int Y) DropSteps => ((int)MathF.Round(dragOffset.X / StepX), (int)MathF.Round(dragOffset.Y / StepY));

        private MapRoom? RoomAt(Vector2 position)
        {
            if (!ContentBounds.Contains(position))
            {
                return null;
            }

            Vector2 offset = Offset;

            return map.Rooms.FirstOrDefault(room => BoundsOf(PositionOf(room) + offset).Contains(position));
        }

        private static RectF BoundsOf(Vector2 middle) =>
            new(middle.X - BoxWidth / 2, middle.Y - BoxHeight / 2, BoxWidth, BoxHeight);

        private static RectF PinBounds(MapRoom room, Vector2 offset)
        {
            RectF box = BoundsOf(PositionOf(room) + offset);

            return new RectF(box.Right - PinSize, box.Y, PinSize, PinSize);
        }

        /// <summary>From the grid's origin to where it's drawn: in whole units, so that text stays sharp while dragging.</summary>
        private Vector2 Offset
        {
            get
            {
                Vector2 offset = ContentBounds.Center - center;

                return new Vector2(MathF.Round(offset.X), MathF.Round(offset.Y));
            }
        }

        /// <summary>The middle of a room's box as it's drawn: under the mouse while it's dragged.</summary>
        private Vector2 DrawnPosition(MapRoom room, Vector2 offset)
        {
            Vector2 position = PositionOf(room) + offset;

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

            if (dragged.Count == 0)
            {
                return;
            }

            // where the room would land, and what's dragged over everything else
            (int dx, int dy) = DropSteps;

            DrawOutline(BoundsOf(PositionOf(boxes[pressedRoom!.Value].Room) + new Vector2(dx * StepX, dy * StepY) + offset),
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

            DrawLine(from, to, isDotted ? DotSpacing : 1);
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

            Vector2 to = from + new Vector2(step.X, step.Y) * length;

            DrawLine(from, to, 1);

            return to;
        }

        /// <summary>From the middle of a box to where lines leave it on a side: the middle of an edge, or a corner.</summary>
        private static Vector2 SideOffset(MapStep? side) =>
            side is MapStep step ? new Vector2(step.X * BoxWidth / 2, step.Y * BoxHeight / 2) : Vector2.Zero;

        // UILayout has no lines at an angle that respect clipping, so they're drawn as dots, touching or apart
        private void DrawLine(Vector2 from, Vector2 to, float spacing)
        {
            RectF area = new(Math.Min(from.X, to.X) - PathWidth, Math.Min(from.Y, to.Y) - PathWidth,
                Math.Abs(from.X - to.X) + PathWidth * 2, Math.Abs(from.Y - to.Y) + PathWidth * 2);

            if (!area.Intersects(ContentBounds))
            {
                return;
            }

            GraphicsContext2D graphics = Layout.Current.GraphicsContext;
            UIColor pathColor = Layout.Current.Theme.MutedText;
            int count = Math.Max(1, (int)(Vector2.Distance(from, to) / spacing));

            for (int i = 0; i <= count; i++)
            {
                Vector2 at = Vector2.Lerp(from, to, (float)i / count);

                graphics.DrawRectangle(new RectF(at.X - PathWidth / 2, at.Y - PathWidth / 2, PathWidth, PathWidth), pathColor);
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

            for (int i = box.Room.HasLookalikes ? StackDepth : 0; i > 0; i--)
            {
                RectF behind = new(bounds.X + i * StackStep, bounds.Y + i * StackStep, bounds.Width, bounds.Height);

                graphics.DrawRectangle(behind, theme.Surface);
                DrawOutline(behind, theme.MutedText);
            }

            graphics.DrawRectangle(bounds, isCurrent ? theme.Accent : theme.Border);
            graphics.DrawRectangle(new RectF(bounds.X + border, bounds.Y + border, bounds.Width - border * 2,
                bounds.Height - border * 2), isCurrent ? theme.Active : theme.Surface);

            font.MeasureString("Ag", out _, out float lineHeight);

            float y = middle.Y - box.Lines.Count * lineHeight / 2;

            foreach (string line in box.Lines)
            {
                font.MeasureString(line, out float width, out _);

                graphics.DrawText(line, font, MathF.Round(middle.X - width / 2), MathF.Round(y), theme.Text);

                y += lineHeight;
            }

            foreach (MapExit exit in map.Exits.Where(exit => exit.Room == box.Room.Id && exit.Side == null))
            {
                DrawArrow(bounds, exit.IsUp, box.Room.HasLookalikes);
            }

            if (box.Room.IsPinned)
            {
                DrawPin(bounds);
            }
        }

        /// <summary>A small pin in a box's top right corner: a head, a rim and a needle.</summary>
        private static void DrawPin(RectF box)
        {
            GraphicsContext2D graphics = Layout.Current.GraphicsContext;
            UIColor color = Layout.Current.Theme.Warning;

            float x = box.Right - PinSize / 2 - 1;
            float y = box.Y + 3;

            graphics.DrawRectangle(new RectF(x - 2, y, 4, 4), color);
            graphics.DrawRectangle(new RectF(x - 4, y + 4, 8, 2), color);
            graphics.DrawRectangle(new RectF(x - 0.5f, y + 6, 1, 4), color);
        }

        /// <summary>A small arrow above a box or below it, between where the lines leave.</summary>
        private static void DrawArrow(RectF box, bool isUp, bool isStack)
        {
            GraphicsContext2D graphics = Layout.Current.GraphicsContext;
            UIColor color = Layout.Current.Theme.MutedText;

            float x = MathF.Round(box.X + box.Width / 4);
            float top = MathF.Round(box.Y) - ArrowDistance - ArrowHeight;
            float bottom = MathF.Round(box.Bottom) + ArrowDistance + ArrowHeight - 1 + (isStack ? StackDepth * StackStep : 0);

            for (int i = 0; i < ArrowHeight; i++)
            {
                float y = isUp ? top + i : bottom - i;

                graphics.DrawRectangle(new RectF(x - i, y, i * 2 + 1, 1), color);
            }
        }

        private static void DrawOutline(RectF bounds, UIColor color)
        {
            GraphicsContext2D graphics = Layout.Current.GraphicsContext;

            graphics.DrawRectangle(new RectF(bounds.X, bounds.Y, bounds.Width, 1), color);
            graphics.DrawRectangle(new RectF(bounds.X, bounds.Bottom - 1, bounds.Width, 1), color);
            graphics.DrawRectangle(new RectF(bounds.X, bounds.Y, 1, bounds.Height), color);
            graphics.DrawRectangle(new RectF(bounds.Right - 1, bounds.Y, 1, bounds.Height), color);
        }

        /// <summary>A room's name as lines that fit its box, with "..." if there's more.</summary>
        private List<string> WrapName(string name)
        {
            List<string> lines = [];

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
            font.MeasureString(line, out float width, out _);

            return width <= BoxWidth - TextMargin * 2;
        }
    }
}
