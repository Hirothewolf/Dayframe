using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView.Model;
using FSO.SimAntics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Panels.CAS
{
    public class UIFamilyCASItem : UITSContainer
    {
        public Texture2D PxWhite;
        public Texture2D Grad;
        public UIImage Background;
        public UIImage SelectedGrad;
        public UILabel FamilyTitle;
        public UIFamiliesCASPanel FParent;
        public List<UIAvatarSelectButton> Btns = new List<UIAvatarSelectButton>();

        public int MaxWidth = 810;
        public int Width;
        public int TitleWidth;
        public float SelectPct { get; set; }

        public UIFamilyCASItem(UIFamiliesCASPanel parent, FAMI family, VM vm, int maxWidth = 810)
        {
            MaxWidth = maxWidth;
            FParent = parent;
            var gd = GameFacade.GraphicsDevice;

            PxWhite = TextureGenerator.GetPxWhite(gd);
            // DF-UI-07: Dayframe blueprint family card sized to its members with comfortable horizontal padding.
            Width = Math.Min(MaxWidth - 16, Math.Max(220, 100 * family.FamilyGUIDs.Length + 36));

            var fams = family.ChunkParent.Get<FAMs>(family.ChunkID);

            FamilyTitle = new UILabel();
            FamilyTitle.CaptionStyle = FamilyTitle.CaptionStyle.Clone();
            FamilyTitle.CaptionStyle.Color = UIBlueprintStyle.NavyText;
            FamilyTitle.CaptionStyle.Size = 18;
            FamilyTitle.Position = new Vector2(0, 12);
            FamilyTitle.Size = new Vector2(MaxWidth, 36);
            FamilyTitle.Alignment = TextAlignment.Center | TextAlignment.Middle;
            FamilyTitle.Caption = fams?.GetString(0) ?? "";
            Add(FamilyTitle);

            TitleWidth = Math.Min(Width - 20, Math.Max(148, (int)FamilyTitle.CaptionStyle.MeasureString(FamilyTitle.Caption).X + 44));

            //display heads of all family members
            InitAvatarList(family.FamilyGUIDs, vm);
            SelectPct = SelectPct;
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = Opacity;
            var cardRect = new Rectangle((MaxWidth - Width) / 2, 42, Width, 126);

            // DF-UI-07: satin navy blueprint card with flat gold frame (intensified gold rim when selected).
            UIBlueprintStyle.DrawPanel(this, batch, cardRect, a);
            if (SelectPct > 0.01f)
            {
                var rim = new Rectangle(cardRect.X - 2, cardRect.Y - 2, cardRect.Width + 4, cardRect.Height + 4);
                UIBlueprintStyle.FillRounded(this, batch, rim, 18, UIBlueprintStyle.Gold * (SelectPct * a));
                var inner = new Rectangle(cardRect.X + 5, cardRect.Y + 5, cardRect.Width - 10, cardRect.Height - 10);
                UIBlueprintStyle.FillRounded(this, batch, inner, 12, UIBlueprintStyle.Navy * a);
                UIBlueprintStyle.DrawGrid(this, batch, inner, 24, UIBlueprintStyle.Grid * a);
            }

            // Family surname pill: matte ivory normally, warm flat gold when selected.
            var pillRect = new Rectangle((MaxWidth - TitleWidth) / 2, 12, TitleWidth, 36);
            var pillFill = Color.Lerp(UIBlueprintStyle.Ivory, UIBlueprintStyle.Gold, SelectPct);
            UIBlueprintStyle.FillRingedRounded(this, batch, pillRect, 18, 3, pillFill, a);

            FamilyTitle.Opacity = a;
            foreach (var btn in Btns) btn.Opacity = a;
            base.Draw(batch);
        }

        public void InitAvatarList(uint[] guids, VM vm)
        {
            int i = 0;
            foreach (var btn in Btns)
            {
                Remove(btn);
            }
            Btns.Clear();

            i = 0;
            var step = guids.Length > 1 ? Math.Min(100, (Width - 96) / Math.Max(1, guids.Length - 1)) : 100;
            var baseX = MaxWidth / 2 - (guids.Length - 1) * step / 2;
            foreach (var sim in guids)
            {
                var fam = vm.Context.CreateObjectInstance(sim, LotTilePos.OUT_OF_WORLD, Direction.NORTH).BaseObject;
                fam.Tick();
                var btn = new UIAvatarSelectButton(UIIconCache.GetObject(fam));
                btn.BlueprintStyle = true;
                btn.Opacity = 1f;
                var id = i;
                btn.Name = fam.Name;
                btn.X = baseX + (i++) * step;
                btn.Y = 98;
                btn.DeregisterHandler();
                Btns.Add(btn);
                Add(btn);
                fam.Delete(true, vm.Context);
            }
        }

        public override void Selected()
        {
            base.Selected();
            FamilyTitle.CaptionStyle.Color = UIBlueprintStyle.NavyText;
            GameFacade.Screens.Tween.To(this, 0.25f, new Dictionary<string, float>() { { "SelectPct", 1f } }, TweenQuad.EaseOut);
            FParent.SetSelection(ItemID);
        }

        public override void Deselected()
        {
            base.Deselected();
            FamilyTitle.CaptionStyle.Color = UIBlueprintStyle.NavyText;
            GameFacade.Screens.Tween.To(this, 0.25f, new Dictionary<string, float>() { { "SelectPct", 0f } }, TweenQuad.EaseOut);
        }
    }
}
