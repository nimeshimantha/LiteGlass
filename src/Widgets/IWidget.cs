using LiteGlass.Core;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

public enum MouseButton
{
    Left,
    Right,
    Middle
}

public interface IWidget
{
    string Id { get; }
    Rect Bounds { get; set; }
    WidgetPlacement Placement { get; set; }

    /// <summary>
    /// Updates widget state and returns true if a repaint is required.
    /// </summary>
    bool Update(double dtSeconds);

    /// <summary>
    /// Renders the widget into local DIP coordinates [0..Bounds.Width, 0..Bounds.Height].
    /// </summary>
    void Render(RenderEngine gfx, ID2D1RenderTarget rt);

    /// <summary>
    /// Handles a mouse click in local DIP coordinates. Returns true if consumed.
    /// </summary>
    bool OnMouseClick(float x, float y, MouseButton button);

    /// <summary>
    /// Handles a drag delta in screen pixels.
    /// </summary>
    void OnDrag(float dx, float dy);
}
