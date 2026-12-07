using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Controls.Catalog;
using FSO.Client.UI.Framework;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Panels.LiveSubpanels.Catalog
{
    public class UICatalogItem : UITSContainer
    {
        public static Dictionary<uint, Texture2D> IconCache = new Dictionary<uint, Texture2D>();
        // DF-UI-08 (0058): rounded-card icons of the special entries (walls, floors, wallpapers), one per provider type and id. The browse
        // panel creates new provider instances on every category change, so the instance itself is not a stable key.
        private static Dictionary<(Type, ulong), Texture2D> SpecialIconCache = new Dictionary<(Type, ulong), Texture2D>();
        public Texture2D BG;
        public Texture2D Icon;
        public Texture2D Outline;
        public bool Outlined;

        public UILabel PriceLabel;
        private UIBuyBrowsePanel BudgetProvider;

        public override void Draw(UISpriteBatch SBatch)
        {
            DrawLocalTexture(SBatch, BG, null, new Vector2(BG.Width-90, BG.Height-105) / -2, Vector2.One, Color.White); // DF-UI-08 (0056): df_catalog_item_bg carries its final colour
            var iconSize = 55f;
            if (Icon != null && !Icon.IsDisposed && Icon.Width > 0 && Icon.Height > 0)
            {
                
                if (Icon.Width / (float)Icon.Height < 1.1f || Icon.Width == 127 || Icon.Width == 128)
                {
                    // DF-UI-08 (0056): a square 55 px thumbnail centred in the rounded tile (it used the 77.7 px diagonal for the old circle).
                    var scale = iconSize / Math.Max(Icon.Width, Icon.Height);
                    DrawLocalTexture(SBatch, Icon, new Rectangle(0, 0, Icon.Width, Icon.Height), new Vector2((Icon.Width*scale-90) / -2, (Icon.Height*scale-105) / -2), new Vector2(scale));
                }
                else DrawLocalTexture(SBatch, Icon, new Rectangle(0, 0, Icon.Width / 2, Icon.Height), new Vector2((iconSize-90) / -2, (iconSize- 105) / -2), new Vector2(iconSize / Icon.Height, iconSize / Icon.Height));
            }

            if (Outlined) DrawLocalTexture(SBatch, Outline, null, new Vector2(Outline.Width - 90, Outline.Height - 105) / -2, Vector2.One, Color.White); // DF-UI-08 (0056): the gold ring is in the sprite
            base.Draw(SBatch);
        }

        public UICatalogItem(UICatalogElement elem, UIBuyBrowsePanel budgetProvider)
        {
            BG = Content.Get().CustomUI.Get("df_catalog_item_bg.png").Get(GameFacade.GraphicsDevice);
            Icon = (elem.Special?.Res != null) ? GetSpecialIcon(elem.Special.Res, elem.Special.ResID) : GetObjIcon(elem.Item.GUID);
            Outline = Content.Get().CustomUI.Get("df_catalog_item_sel.png").Get(GameFacade.GraphicsDevice);

            PriceLabel = new UILabel();
            PriceLabel.Alignment = TextAlignment.Center | TextAlignment.Middle;
            PriceLabel.Position = new Vector2(0, 110);
            PriceLabel.Size = new Vector2(90, 1);
            PriceLabel.CaptionStyle = PriceLabel.CaptionStyle.Clone();
            PriceLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
            PriceLabel.CaptionStyle.Size = 14;
            PriceLabel.Caption = "§" + elem.Item.Price.ToString();
            Add(PriceLabel);

            BudgetProvider = budgetProvider;
        }

        public override void Selected()
        {
            Outlined = true;
            BudgetProvider.Selected(ItemID);
        }

        public override void Deselected()
        {
            Outlined = false;
        }

        private static Texture2D GetSpecialIcon(UICatalogResProvider res, ulong id)
        {
            var key = (res.GetType(), id);
            if (!SpecialIconCache.TryGetValue(key, out var cached) || (cached != null && cached.IsDisposed))
            {
                // A rounded-card copy of the provider's icon (no colour keying); the provider keeps ownership of the source.
                cached = UIIconCache.GetRoundedCatalogIcon(res.GetIcon(id));
                SpecialIconCache[key] = cached;
            }
            return cached;
        }

        public Texture2D GetObjIcon(uint GUID)
        {
            if (!IconCache.TryGetValue(GUID, out var cached) || (cached != null && cached.IsDisposed))
            {
                cached = UIIconCache.ResolveCatalogIcon(GUID);
                IconCache[GUID] = cached;
            }
            return cached;
        }

        public static void ClearIconCache()
        {
            IconCache.Clear();
            SpecialIconCache.Clear();
            UIIconCache.ClearCatalogIconCache();
        }
    }
}
