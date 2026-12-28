using System.Drawing;
using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>A picture, as large as fits in a box of a fixed size, so that nothing moves when it arrives.</summary>
    public class CoverView : UIElement
    {
        private UIImage? image;

        /// <summary>Null for none (yet).</summary>
        public UIImage? Image
        {
            get => image;

            set
            {
                if (value == image)
                {
                    return;
                }

                image = value;

                InvalidateVisual();
            }
        }

        protected override void DrawContents()
        {
            base.DrawContents();

            if (image == null)
            {
                return;
            }

            float scale = Math.Min(ContentBounds.Width / image.Width, ContentBounds.Height / image.Height);

            float width = image.Width * scale;
            float height = image.Height * scale;

            RectF area = new(ContentBounds.X + ((ContentBounds.Width - width) / 2), ContentBounds.Y, width, height);

            Layout.Current.GraphicsContext.DrawImage(image, new Rectangle(0, 0, image.Width, image.Height), area, UIColor.White);
        }
    }
}
