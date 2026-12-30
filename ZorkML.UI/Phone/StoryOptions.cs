namespace ZorkML.UI
{
    /// <summary>How a <see cref="StoryScreen"/> is used, and what's remembered of its layout.</summary>
    /// <param name="IsForTouch">Whether it's used with a finger, and not with a mouse.</param>
    /// <param name="IsTypedInto">Whether the player types at a prompt in the text, and not into a text box of the app's.</param>
    /// <param name="GetMapShare">How much of the room the player gave the map, or null if they left it: beside the story (true), or
    /// above it.</param>
    /// <param name="SetMapShare">Remembers that. Called all the time while the player drags.</param>
    /// <param name="MapZoom">How large the map is drawn (<see cref="MapView.Zoom"/>).</param>
    /// <param name="SetMapZoom">Remembers that.</param>
    public record StoryOptions(bool IsForTouch, bool IsTypedInto, Func<bool, float?> GetMapShare, Action<bool, float?> SetMapShare,
        float MapZoom, Action<float> SetMapZoom);
}
