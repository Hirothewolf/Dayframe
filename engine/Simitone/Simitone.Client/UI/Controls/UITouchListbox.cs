using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using FSO.Client;
using FSO.Content;
using Simitone.Client.UI.Model;
using Microsoft.Xna.Framework.Graphics;
using FSO.Common.Utils;

namespace Simitone.Client.UI.Controls
{
    public class UITouchStringList : UIContainer
    {
        public UIImage Outline;
        public UITouchScroll ScrollElem;
        public event Action<int> OnSelectionChange;

        private Vector2 _Size;
        public override Vector2 Size
        {
            get
            {
                return _Size;
            }

            set
            {
                _Size = value;
                Outline.Width = value.X;
                Outline.Height = value.Y;
                ScrollElem.Size = new Vector2(value.X - 12, value.Y - 12);
            }
        }

        public List<string> BackingList = new List<string>();

        public UITouchStringList()
        {
            var gd = GameFacade.GraphicsDevice;
            var ui = Content.Get().CustomUI;

            ScrollElem = new UITouchScroll(GetLength, GetElemAt);
            ScrollElem.VerticalMode = true;
            ScrollElem.Position = new Vector2(6);
            ScrollElem.ItemWidth = 38;
            ScrollElem.DrawBounds = false;
            ScrollElem.Margin = 6;
            ScrollElem.SetScroll(-6);
            Add(ScrollElem);

            Outline = new UIImage(ui.Get("df_cat_btn_base.png").Get(gd)).With9Slice(25, 25, 25, 25);
            Outline.Visible = false;
            Add(Outline);
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = Math.Max(0f, Math.Min(1f, Opacity));
            var r = new Rectangle(0, 0, (int)Size.X, (int)Size.Y);
            if (r.Width > 4 && r.Height > 4)
            {
                UIBlueprintStyle.FillRounded(this, batch, r, 10, UIBlueprintStyle.Gold * (0.75f * a));
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(2, 2, r.Width - 4, r.Height - 4), 8, UIBlueprintStyle.NavyDeep * a);
            }
            base.Draw(batch);
        }

        public void SelectionChanged(int id)
        {
            OnSelectionChange?.Invoke(id);
        }

        public void Refresh()
        {
            ScrollElem.Reset();
        }

        public int GetLength()
        {
            return BackingList.Count;
        }

        public UITSContainer GetElemAt(int i)
        {
            return new UITouchStringListItem(BackingList[i], new Point((int)Size.X-12, ScrollElem.ItemWidth), this);
        }
    }

    public class UITouchStringListItem : UITSContainer
    {
        public string Value;
        public Point ESize;
        public bool Outlined;
        public UITouchStringList TParent;
        public UILabel Label;
        private Texture2D Px;
        public float SelectPct { get; set; }
        
        public UITouchStringListItem(string value, Point esize, UITouchStringList parent)
        {
            TParent = parent;
            Value = value;
            ESize = esize;
            Px = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);
            Label = new UILabel();
            Label.CaptionStyle = Label.CaptionStyle.Clone();
            Label.CaptionStyle.Size = 17;
            Label.CaptionStyle.Color = UIBlueprintStyle.Ivory;
            Label.Alignment = TextAlignment.Middle | TextAlignment.Left;
            Label.Caption = Label.CaptionStyle.TruncateToWidth(value, esize.X-20);
            Label.Size = esize.ToVector2();
            Label.X += 10;
            Add(Label);

            SelectPct = SelectPct;
        }
        
        public override void Selected()
        {
            Outlined = true;
            Label.CaptionStyle.Color = UIBlueprintStyle.NavyText;
            GameFacade.Screens.Tween.To(this, 0.22f, new Dictionary<string, float>() { { "SelectPct", 1f } }, TweenQuad.EaseOut);
            TParent.SelectionChanged(ItemID);
        }

        public override void Deselected()
        {
            Label.CaptionStyle.Color = UIBlueprintStyle.Ivory;
            GameFacade.Screens.Tween.To(this, 0.22f, new Dictionary<string, float>() { { "SelectPct", 0f } }, TweenQuad.EaseOut);
            Outlined = false;
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (SelectPct > 0.01f)
            {
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(2, 2, Math.Max(4, (int)(ESize.X * SelectPct) - 4), ESize.Y - 4), 6, UIBlueprintStyle.Gold * Opacity);
            }
            base.Draw(batch);
        }
    }
}
