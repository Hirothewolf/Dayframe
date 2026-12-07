using FSO.Client;
using FSO.Client.UI.Framework;
using FSO.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Rendering.Framework.IO;

namespace Simitone.Client.UI.Controls
{
    public class UITouchScroll : UICachedContainer
    {
        public int ItemWidth;
        public Texture2D ScrollEdgeL;
        public Texture2D ScrollEdgeR;
        public bool DrawBounds = true;
        public int Margin;
        public bool VerticalMode;

        private UIMouseEventRef HitTest;

        private float Scroll;
        private float ScrollVelocity;

        private Func<int> LengthProvider;
        // DF-UI-08 (0057): the item count read by Update, so Draw does not call the provider every frame.
        private int CachedLength;
        private Func<int, UITSContainer> ElemProvider;

        public UITouchScroll(Func<int> lengthProvider, Func<int, UITSContainer> elemProvider) : base()
        {
            var ui = Content.Get().CustomUI;
            ScrollEdgeL = ui.Get("df_scroll_edge_l.png").Get(GameFacade.GraphicsDevice);
            ScrollEdgeR = ui.Get("df_scroll_edge_r.png").Get(GameFacade.GraphicsDevice);
            HitTest = ListenForMouse(new Rectangle(0, 0, (int)Size.X, (int)Size.Y), new UIMouseEvent(MouseEvents));

            LengthProvider = lengthProvider;
            ElemProvider = elemProvider;
        }

        private int MouseDownTime;
        private int MouseDownID = -1;
        private Point MouseDownAt;
        private bool InScroll;
        private UITSContainer LastSelected;
        private List<float> ScrollVelocityHistory = new List<float>();

        public void MouseEvents(UIMouseEventType type, UpdateState state)
        {
            switch (type)
            {
                case UIMouseEventType.MouseDown:
                    MouseDownID = state.CurrentMouseID;
                    MouseDownTime = 0;
                    MouseDownAt = state.MouseState.Position;
                    InScroll = false;
                    ScrollVelocity = 0;
                    break;
                case UIMouseEventType.MouseUp:
                    if (!InScroll)
                    {
                        Select(GlobalPoint(MouseDownAt.ToVector2()).ToPoint());
                    }
                    else
                    {
                        //calculate scroll velocity
                        if (ScrollVelocityHistory.Count > 1)
                        {
                            int total = 0;
                            ScrollVelocity = 0f;
                            for (int i = 1; i < ScrollVelocityHistory.Count; i++)
                            {
                                total++;
                                ScrollVelocity += ScrollVelocityHistory[i];
                            }
                            ScrollVelocity /= total;
                        }
                        ScrollVelocityHistory.Clear();
                    }

                    InScroll = false;
                    MouseDownID = -1;
                    break;
            }
        }

        private int GetPAxis(Point p)
        {
            return (VerticalMode) ? p.Y : p.X;
        }

        private float GetPAxis(Vector2 p)
        {
            return (VerticalMode) ? p.Y : p.X;
        }

        public void Select(Point at)
        {
            var coord = GetPAxis(at) + Scroll;
            if (coord < 0) return;
            var item = (int)Math.Floor(coord / ItemWidth);
            if (item < 0 || item >= LengthProvider()) return;
            var rItem = GetOrPrepare(item);
            if (rItem != null)
            {
                LastSelected?.Deselected();
                rItem.Selected();
                LastSelected = rItem;
            }
        }

        public UITSContainer GetOrPrepare(int id)
        {
            var item = Children.Where(x => (x as UITSContainer)?.ItemID == id).FirstOrDefault() as UITSContainer;
            if (item == null)
            {
                item = ElemProvider(id);
                item.Visible = false;
                item.ItemID = id;
                if (id == LastSelected?.ItemID)
                {
                    item.Restored();
                    LastSelected = item;
                }
                Add(item);
            }
            return item;
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            var sizeRect = new Rectangle(0, 0, (int)Size.X, (int)Size.Y);
            if (!sizeRect.Equals(HitTest.Region))
            {
                HitTest.Region = sizeRect;
            }

            var length = LengthProvider();
            CachedLength = length;

            //perform scroll and input management.

            if (MouseDownID != -1)
            {
                var lastMouse = state.MouseStates.FirstOrDefault(x => x.ID == MouseDownID);
                if (lastMouse != null)
                {
                    var pos = lastMouse.MouseState.Position;
                    if (!InScroll)
                    {
                        if (Math.Abs(GetPAxis(pos - MouseDownAt)) > 25) InScroll = true;
                    }
                    if (InScroll)
                    {
                        ScrollVelocity = -GetPAxis(pos - MouseDownAt);
                        MouseDownAt = pos;
                    }
                }
            }

            ScrollVelocityHistory.Insert(0, ScrollVelocity);
            if (ScrollVelocityHistory.Count > 5) ScrollVelocityHistory.RemoveAt(ScrollVelocityHistory.Count - 1);

            Scroll += ScrollVelocity;
            ScrollVelocity *= 0.9f;
            Scroll = Math.Max(-Margin, Math.Min(length * ItemWidth - GetPAxis(Size) + Margin, Scroll));

            //update children positions.
            //delete ones that are not 

            var untouched = new HashSet<UIElement>(Children);

            var b = (int)(Scroll / ItemWidth);
            var e = b + (GetPAxis(Size) + (ItemWidth - 1)) / ItemWidth;
            for (int i=b; i<e; i++)
            {
                if (i < 0) continue;
                if (i >= length) break;
                var item = GetOrPrepare(i);
                untouched.Remove(item);
                if (VerticalMode) item.Y = i * ItemWidth - Scroll;
                else item.X = i * ItemWidth - Scroll;
                item.Visible = true;
            }

            foreach (var child in untouched)
            {
                Children.Remove(child);
            }

            Invalidate();
        }

        public void SetScroll(float value)
        {
            Scroll = value;
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            base.Draw(batch);
            if (DrawBounds)
            {
                // DF-UI-08 (0057): the NavyDeep fades would show as dark bands over the translucent bar, so each one is drawn only
                // where content is hidden: the leading (left/top) fade once scrolled past the start, the trailing (right/bottom)
                // fade while content extends past the end of the view. Extents use the clamp of Update (length * ItemWidth, Scroll).
                float view = GetPAxis(Size);
                float contentEnd = CachedLength * ItemWidth - Scroll;
                bool hiddenBefore = Scroll > 0.5f;
                bool hiddenAfter = contentEnd > view + 0.5f;
                if (VerticalMode)
                {
                    if (hiddenBefore) DrawLocalTexture(batch, ScrollEdgeL, null, new Vector2(Size.X / 2 - 64, 0), Vector2.One, Color.White, (float)Math.PI/2f, new Vector2(0, ScrollEdgeL.Height));
                    if (hiddenAfter) DrawLocalTexture(batch, ScrollEdgeR, null, new Vector2(Size.X / 2 - 64, Size.Y - 15), Vector2.One, Color.White, (float)Math.PI / 2f, new Vector2(0, ScrollEdgeL.Height));
                }
                else
                {
                    if (hiddenBefore) DrawLocalTexture(batch, ScrollEdgeL, new Vector2(0, Size.Y / 2 - 64));
                    if (hiddenAfter) DrawLocalTexture(batch, ScrollEdgeR, new Vector2(Size.X - 15, Size.Y / 2 - 64));
                }
            }
        }

        public void Reset()
        {
            var children = new List<UIElement>(Children);
            foreach (var child in children)
            {
                Remove(child);
            }
            LastSelected = null;
        }
    }

    public class UITSContainer : UIContainer
    {
        public int ItemID;
        public virtual void Selected()
        {

        }

        public virtual void Deselected()
        {

        }

        /// <summary>
        /// Called when the scroller recreates the item that was the last selection (no tap involved).
        /// By default it behaves like a selection; items whose Selected() toggles state override it.
        /// </summary>
        public virtual void Restored()
        {
            Selected();
        }
    }
}
