using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.Engine.TSOTransaction;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Drivers;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Simitone.Client.UI.Panels
{
    public class UIHouseSelectPanel : UIContainer
    {
        public UIDiagonalStripe Diag;
        public UIDiagonalStripe TitleStripe;

        public UILabel StreetTitle;
        public UILabel LotTitle;
        public UILabel LotDescription;
        public UILabel SecondaryText;
        public UIHouseFamilyList FamilyDisplay;

        public UIBigButton EnterLot;
        public UIBigButton More;

        public event Action<int> OnSelected;
        public int HouseID;

        public List<UIBigButton> OptionButtons = new List<UIBigButton>();

        private Rectangle CardRect;
        private int HeaderRuleY;
        private bool Killing;

        private float _PanelAlpha;
        public float PanelAlpha
        {
            get { return _PanelAlpha; }
            set
            {
                _PanelAlpha = Math.Max(0f, Math.Min(1f, value));
                float a = _PanelAlpha;
                X = -(1f - a) * 18f;
                // Alpha is applied explicitly in Draw and on children; keep container BlendColor neutral to avoid FreeSO _OpacityDirty stalls.
                Opacity = 1f;
                BlendColor = Color.White;
                ApplyElementAlphas();
            }
        }

        private float _MoreTween;
        public float MoreTween
        {
            get { return _MoreTween; }
            set
            {
                _MoreTween = Math.Max(0f, Math.Min(1f, value));
                ApplyElementAlphas();
            }
        }

        private void ApplyElementAlphas()
        {
            float a = _PanelAlpha;
            float mainA = a * (1f - _MoreTween);
            float optA = a * _MoreTween;

            if (StreetTitle != null) { StreetTitle.Opacity = a; StreetTitle.Visible = a > 0.01f; }
            if (LotTitle != null) { LotTitle.Opacity = a; LotTitle.Visible = a > 0.01f; }
            if (LotDescription != null) { LotDescription.Opacity = mainA; LotDescription.Visible = mainA > 0.01f; }
            if (SecondaryText != null) { SecondaryText.Opacity = mainA; SecondaryText.Visible = mainA > 0.01f; }

            // Keep button Opacity at 1f while active (controlled only by MoreTween/Kill) so clicks work during open fade-in.
            float mainInteractive = Killing ? 0.99f : (1f - _MoreTween);
            float optInteractive = Killing ? 0.99f : _MoreTween;
            if (EnterLot != null) { EnterLot.Opacity = mainInteractive; EnterLot.VisualAlpha = a; EnterLot.Visible = mainA > 0.01f; }
            if (More != null) { More.Opacity = mainInteractive; More.VisualAlpha = a; More.Visible = mainA > 0.01f; }
            if (FamilyDisplay != null)
            {
                FamilyDisplay.SetOpacity(mainA);
                FamilyDisplay.Visible = mainA > 0.01f;
            }
            foreach (var btn in OptionButtons)
            {
                btn.Opacity = optInteractive;
                btn.VisualAlpha = a;
                btn.Visible = optA > 0.01f;
            }
        }

        public UIHouseSelectPanel(int houseID)
        {
            var screen = GameFacade.Screens.CurrentUIScreen;
            HouseID = houseID;

            // DF-UI-07: keep clear of UINeighbourhoodSwitcher's left button column (X=17..113) on desktop widths.
            int cardX = screen.ScreenWidth >= 960 ? 128 : 24;
            int cardW = Math.Min(496, Math.Max(340, screen.ScreenWidth / 2 - cardX - 14));
            int cardH = Math.Min(screen.ScreenHeight - 48, 590);
            int cardY = (screen.ScreenHeight - cardH) / 2;
            CardRect = new Rectangle(cardX, cardY, cardW, cardH);

            // Kept for field compatibility, hidden in favour of Dayframe UIBlueprintStyle card.
            Diag = new UIDiagonalStripe(new Point(cardW, cardH), UIDiagonalStripeSide.RIGHT, Color.Transparent);
            Diag.Visible = false;
            Add(Diag);
            TitleStripe = new UIDiagonalStripe(new Point(cardW, 92), UIDiagonalStripeSide.RIGHT, Color.Transparent);
            TitleStripe.Visible = false;
            Add(TitleStripe);

            ListenForMouse(CardRect, (e, s) => { });

            var neigh = Content.Get().Neighborhood;
            var house = neigh.GetHouse(houseID);
            var street = neigh.StreetNames;
            var assignment = street.Get<STR>(2001)?.GetString(houseID - 1);

            int streetName;
            string streetStr = null;
            if (assignment != null && int.TryParse(assignment, out streetName))
            {
                streetStr = street.Get<STR>(2000)?.GetString(streetName - 1, STR.DisplayLangCode)?.Replace("%s", houseID.ToString());
            }

            var nameDesc = neigh.GetHouseNameDesc(houseID);
            var name = nameDesc.Item1;
            bool hasCustomName = !string.IsNullOrWhiteSpace(name) && name != streetStr;

            int padX = 26;
            int contentW = cardW - padX * 2;

            if (hasCustomName)
            {
                if (streetStr != null)
                {
                    StreetTitle = new UILabel();
                    StreetTitle.Position = new Vector2(cardX + padX, cardY + 18);
                    StreetTitle.Size = new Vector2(contentW, 22);
                    StreetTitle.Alignment = TextAlignment.Left | TextAlignment.Middle;
                    InitLabel(StreetTitle, 14, UIBlueprintStyle.Gold);
                    StreetTitle.Caption = streetStr;
                }

                LotTitle = new UILabel();
                LotTitle.Position = new Vector2(cardX + padX, cardY + (streetStr != null ? 40 : 24));
                LotTitle.Size = new Vector2(contentW, 38);
                LotTitle.Alignment = TextAlignment.Left | TextAlignment.Middle;
                InitLabel(LotTitle, (name != null && name.Length > 22) ? 23 : 28, UIBlueprintStyle.Ivory);
                LotTitle.Caption = name;
            }
            else
            {
                LotTitle = new UILabel();
                LotTitle.Position = new Vector2(cardX + padX, cardY + 26);
                LotTitle.Size = new Vector2(contentW, 40);
                LotTitle.Alignment = TextAlignment.Left | TextAlignment.Middle;
                var titleText = !string.IsNullOrWhiteSpace(streetStr) ? streetStr : (!string.IsNullOrWhiteSpace(name) ? name : FSO.Client.GameContent.ContentStrings.TrFormat("@house.default_title", houseID));
                InitLabel(LotTitle, (titleText.Length > 22) ? 23 : 28, UIBlueprintStyle.Ivory);
                LotTitle.Caption = titleText;
            }

            HeaderRuleY = cardY + 86;

            var family = neigh.GetFamilyForHouse((short)houseID);

            LotDescription = new UILabel();
            LotDescription.Position = new Vector2(cardX + padX, HeaderRuleY + 18);
            InitLabel(LotDescription, 16, UIBlueprintStyle.SoftIvory);
            LotDescription.Size = new Vector2(contentW, Math.Max(120, cardH - 250));
            LotDescription.Wrapped = true;
            LotDescription.Alignment = TextAlignment.Top | TextAlignment.Left;

            SecondaryText = new UILabel();
            SecondaryText.Position = new Vector2(cardX + padX, cardY + cardH - 114);
            InitLabel(SecondaryText, 15, UIBlueprintStyle.Gold);
            SecondaryText.Size = new Vector2(contentW, 32);
            SecondaryText.Wrapped = true;
            SecondaryText.Alignment = TextAlignment.Bottom | TextAlignment.Right;

            var moveInID = (UIScreen.Current as Screens.TS1GameScreen).MoveInFamily;
            var moveIn = (moveInID == null) ? null : Content.Get().Neighborhood.GetFamily((ushort)moveInID.Value);
            var buttonValid = true;

            if (family != null)
            {
                var famUI = new UIHouseFamilyList(family, contentW);
                famUI.Position = new Vector2(cardX + padX, HeaderRuleY + 56);
                Add(famUI);
                FamilyDisplay = famUI;

                LotDescription.Y = HeaderRuleY + 132;
                LotDescription.Size = new Vector2(contentW, Math.Max(80, cardH - 350));

                LotDescription.Caption = GameFacade.Strings.GetString("134", "0", new string[] {
                    Content.Get().Neighborhood.MainResource.Get<FAMs>(family.ChunkID)?.GetString(0) ?? "?",
                    FormatSimoleons(family.ValueInArch + family.Budget),
                    family.FamilyFriends.ToString()
                    });

                if (moveIn != null)
                {
                    SecondaryText.Caption = GameFacade.Strings.GetString("132", "15");
                    buttonValid = false;
                }
            }
            else
            {
                LotDescription.Caption = nameDesc.Item2;

                var zones = neigh.ZoningDictionary;
                short result = 1;
                if (!zones.TryGetValue((short)houseID, out result))
                    result = (short)((houseID >= 81 && houseID <= 89) ? 2 : (houseID >= 90 && houseID <= 92) ? 0 : 1);

                if (result > 0)
                {
                    string str;
                    if (moveIn != null)
                    {
                        str = GameFacade.Strings.GetString("134", "18").Substring(8);
                        buttonValid = false;
                    }
                    else
                    {
                        str = GameFacade.Strings.GetString("134", "17").Substring(8);
                    }
                    SecondaryText.Caption = str;
                }
                else
                {
                    var price = house.Get<SIMI>(1)?.PurchaseValue ?? 0;
                    string str;
                    if (houseID >= 90 && houseID <= 92)
                    {
                        var magicoins = neigh.GetMagicoinsForFamily(moveIn ?? family);
                        var requiredMC = int.Parse(GameFacade.Strings.GetString("134", (32 + Math.Abs(91 - houseID)).ToString()));

                        if (moveIn != null)
                        {
                            if (magicoins >= requiredMC)
                            {
                                if (moveIn.Budget >= price)
                                {
                                    str = GameFacade.Strings.GetString("134", "31", new string[] { "", "",
                                    FormatSimoleons(price),
                                    requiredMC.ToString()
                                    });
                                }
                                else
                                {
                                    str = GameFacade.Strings.GetString("134", "38", new string[] { "", "",
                                        FormatSimoleons(price),
                                        requiredMC.ToString(),
                                        moveIn.ChunkParent.Get<FAMs>(moveIn.ChunkID)?.GetString(0) ?? "",
                                        FormatSimoleons(moveIn.Budget)
                                    }).Substring(4);
                                    buttonValid = false;
                                }
                            }
                            else
                            {
                                if (moveIn.Budget >= price)
                                {
                                    str = GameFacade.Strings.GetString("134", "36", new string[] { "", "",
                                        FormatSimoleons(price),
                                        requiredMC.ToString(),
                                        moveIn.ChunkParent.Get<FAMs>(moveIn.ChunkID)?.GetString(0) ?? "",
                                        magicoins.ToString()
                                    }).Substring(4);
                                }
                                else
                                {
                                    str = GameFacade.Strings.GetString("134", "37", new string[] { "", "",
                                        FormatSimoleons(price),
                                        requiredMC.ToString(),
                                        moveIn.ChunkParent.Get<FAMs>(moveIn.ChunkID)?.GetString(0) ?? "",
                                        magicoins.ToString()
                                    }).Substring(4);
                                    buttonValid = false;
                                }
                                buttonValid = false;
                            }
                        }
                        else
                        {
                            str = GameFacade.Strings.GetString("134", "29", new string[] { "", "",
                                FormatSimoleons(price),
                                requiredMC.ToString()
                            }).Substring(4);
                        }
                    }
                    else
                    {
                        if (moveIn != null)
                        {
                            if (moveIn.Budget >= price)
                            {
                                str = GameFacade.Strings.GetString("134", "5", new string[] { "", "",
                                    FormatSimoleons(price),
                                    FormatSimoleons(moveIn.Budget - price)
                                }).Substring(4);
                            }
                            else
                            {
                                str = GameFacade.Strings.GetString("134", "4", new string[] { "", "",
                                    FormatSimoleons(price),
                                    moveIn.ChunkParent.Get<FAMs>(moveIn.ChunkID)?.GetString(0) ?? "",
                                    FormatSimoleons(moveIn.Budget)
                                }).Substring(4);
                                buttonValid = false;
                            }
                        }
                        else
                        {
                            str = GameFacade.Strings.GetString("134", "1", new string[] { "", "", FormatSimoleons(price) }).Substring(4);
                        }
                    }

                    SecondaryText.Caption = str;
                    SecondaryText.CaptionStyle.Size = 14;
                }
            }

            int btnY = cardY + cardH - 72;
            int moreW = 148;
            int btnGap = 14;

            // DF-UI-07: primary ivory+gold pill for Enter/Move In, secondary navy+gold pill for More.
            EnterLot = new UIBigButton(true);
            EnterLot.ButtonHeight = 50;
            EnterLot.CaptionStyle.Size = 19;
            EnterLot.Caption = (moveIn == null) ? FSO.Client.GameContent.ContentStrings.LocalizeUI("Enter Lot", "Entrar") : FSO.Client.GameContent.ContentStrings.LocalizeUI("Move In", "Mudar-se");
            EnterLot.Width = (moveIn == null) ? (contentW - moreW - btnGap) : contentW;
            EnterLot.Disabled = !buttonValid;
            EnterLot.Position = new Vector2(cardX + padX, btnY);
            EnterLot.OnButtonClick += (b) =>
            {
                OnSelected?.Invoke(houseID);
                if (!UITravelTransition.Enabled) Kill();
            };
            Add(EnterLot);

            More = new UIBigButton(false);
            More.ButtonHeight = 50;
            More.CaptionStyle.Size = 19;
            More.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("More", "Mais");
            More.Width = moreW;
            More.Position = new Vector2(cardX + padX + contentW - moreW, btnY);
            More.OnButtonClick += (btn) => { ShowMore(true); };
            if (moveIn == null) Add(More);

            var optionFunctions = new ButtonClickDelegate[]
            {
                (family == null) ? (ButtonClickDelegate)((btn) => Bulldoze()) : (ButtonClickDelegate)((btn) => Evict(family)),
                (family != null || (houseID >= 81 && houseID <= 89)) ? null : (ButtonClickDelegate)((btn) => Rezone()),
                (ButtonClickDelegate)((btn) => Export()),
                (btn) => ShowMore(false)
            };
            var optionNames = new string[]
            {
                (family == null) ? FSO.Client.GameContent.ContentStrings.LocalizeUI("Bulldoze", "Demolir") : FSO.Client.GameContent.ContentStrings.LocalizeUI("Evict", "Despejar"),
                FSO.Client.GameContent.ContentStrings.LocalizeUI("Rezone", "Rezonear"),
                FSO.Client.GameContent.ContentStrings.LocalizeUI("Export", "Exportar"),
                FSO.Client.GameContent.ContentStrings.LocalizeUI("Back", "Voltar")
            };

            int optW = Math.Min(320, contentW - 24);
            int optX = cardX + (cardW - optW) / 2;
            int optY = HeaderRuleY + 34;

            for (int i = 0; i < optionFunctions.Length; i++)
            {
                bool isBack = (i == optionFunctions.Length - 1);
                var btn = new UIBigButton(!isBack);
                btn.ButtonHeight = 50;
                btn.CaptionStyle.Size = 19;
                btn.Caption = optionNames[i];
                btn.Width = optW;
                btn.Position = new Vector2(optX, optY);
                btn.Disabled = optionFunctions[i] == null;
                btn.OnButtonClick += optionFunctions[i];
                Add(btn);
                optY += 68;
                OptionButtons.Add(btn);
            }

            _MoreTween = 0f;
            PanelAlpha = 0f;
            GameFacade.Screens.Tween.To(this, 0.24f, new Dictionary<string, float>() { { "PanelAlpha", 1f } }, TweenQuad.EaseOut);
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = _PanelAlpha;
            if (a <= 0.005f) return;

            UIBlueprintStyle.DrawPanel(this, batch, CardRect, a);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(CardRect.X + 26, HeaderRuleY, CardRect.Width - 52, 2), UIBlueprintStyle.Gold * a);

            base.Draw(batch);
        }

        public void Bulldoze()
        {
            UIMobileAlert alert = null;
            alert = new UIMobileAlert(new UIAlertOptions()
            {
                Title = FSO.Client.GameContent.ContentStrings.LocalizeUI("Bulldoze Lot", "Demolir Lote"),
                Message = FSO.Client.GameContent.ContentStrings.LocalizeUI(
                    "Do you want to bulldoze and reset this unoccupied lot to its clean state?",
                    "Deseja demolir e restaurar este lote desocupado ao seu estado original limpo?"),
                Buttons = UIAlertButton.YesNo(
                    (b) =>
                    {
                        alert.Close();
                        if (!TryLotChange(FSO.Client.GameContent.ContentStrings.LocalizeUI("Bulldoze Error", "Erro ao Demolir"),
                            () => Content.Get().Neighborhood.BulldozeHouse((short)HouseID))) return;
                        ((TS1GameScreen)UIScreen.Current).TS1NeighPanel.ResetZoom();
                        ((TS1GameScreen)UIScreen.Current).TS1NeighPanel.SelectHouse((short)HouseID);
                    },
                    (b) => { alert.Close(); })
            });
            UIScreen.GlobalShowDialog(alert, true);
        }

        public void Rezone()
        {
            var neigh = Content.Get().Neighborhood;
            short curZone = 0;
            neigh.ZoningDictionary.TryGetValue((short)HouseID, out curZone);
            var targetZoneName = curZone > 0
                ? FSO.Client.GameContent.ContentStrings.LocalizeUI("Residential", "Residencial")
                : FSO.Client.GameContent.ContentStrings.LocalizeUI("Community", "Comunitário");
            UIMobileAlert alert = null;
            alert = new UIMobileAlert(new UIAlertOptions()
            {
                Title = FSO.Client.GameContent.ContentStrings.LocalizeUI("Rezone Lot", "Rezonear Lote"),
                Message = FSO.Client.GameContent.ContentStrings.TrFormat("@house.rezone_confirm", targetZoneName),
                Buttons = UIAlertButton.YesNo(
                    (b) =>
                    {
                        alert.Close();
                        if (!TryLotChange(FSO.Client.GameContent.ContentStrings.LocalizeUI("Rezone Error", "Erro ao Rezonear"),
                            () => neigh.ToggleZone((short)HouseID))) return;
                        ((TS1GameScreen)UIScreen.Current).TS1NeighPanel.ResetZoom();
                        ((TS1GameScreen)UIScreen.Current).TS1NeighPanel.SelectHouse((short)HouseID);
                    },
                    (b) => { alert.Close(); })
            });
            UIScreen.GlobalShowDialog(alert, true);
        }

        public void Export()
        {
            string exported = null;
            if (!TryLotChange(FSO.Client.GameContent.ContentStrings.LocalizeUI("Export Error", "Erro ao Exportar"),
                () => exported = Content.Get().Neighborhood.ExportLot((short)HouseID))) return;
            UIMobileAlert alert = null;
            alert = new UIMobileAlert(new UIAlertOptions()
            {
                Title = FSO.Client.GameContent.ContentStrings.LocalizeUI("Export Lot", "Exportar Lote"),
                Message = FSO.Client.GameContent.ContentStrings.TrFormat("@house.exported_to", exported),
                Buttons = UIAlertButton.Ok((b) => { alert.Close(); })
            });
            UIScreen.GlobalShowDialog(alert, true);
        }

        /// <summary>
        /// FS-05: a bulldoze, rezone or export that fails is reported, and the neighbourhood screen stays open. Their saves
        /// go through the save transaction, so the files are as they were. Fatal errors still propagate.
        /// </summary>
        private static bool TryLotChange(string errorTitle, Action change)
        {
            try
            {
                change();
                return true;
            }
            catch (Exception ex) when (!TS1GameScreen.IsFatalError(ex))
            {
                Console.Error.WriteLine(ex);
                UIMobileAlert alert = null;
                alert = new UIMobileAlert(new UIAlertOptions()
                {
                    Title = errorTitle,
                    Message = ex.Message,
                    Buttons = UIAlertButton.Ok((b) => { alert.Close(); })
                });
                UIScreen.GlobalShowDialog(alert, true);
                return false;
            }
        }

        private static string FormatSimoleons(int amount) =>
            "§" + amount.ToString("##,#0", FSO.Client.GameContent.ContentStrings.Locale.NumberCulture);

        public void Evict(FAMI family)
        {
            if (family == null) return;
            var familyName = family.ChunkParent.Get<FAMs>(family.ChunkID)?.GetString(0) ?? "selected";
            UIMobileAlert evictDialog = null;
            evictDialog = new UIMobileAlert(new UIAlertOptions()
            {
                Title = GameFacade.Strings.GetString("131", "2"),
                Message = GameFacade.Strings.GetString("131", "3", new string[] {
                    familyName.ToString(),
                    FormatSimoleons(family.ValueInArch + family.Budget) }
                ),
                Buttons = UIAlertButton.YesNo(
                    (b) =>
                    {
                        evictDialog.Close();
                        // DF-SAVE-07: a failed eviction is reported like a failed bulldoze, rezone or export (memory is rolled back).
                        TryLotChange(FSO.Client.GameContent.ContentStrings.LocalizeUI("Evict Error", "Erro ao Despejar"),
                            () => ((TS1GameScreen)UIScreen.Current).EvictLot(family, (short)HouseID));
                    },
                    (b) => { evictDialog.Close(); }
                    )
            });
            UIScreen.GlobalShowDialog(evictDialog, true);
        }

        public void ShowMore(bool more)
        {
            GameFacade.Screens.Tween.To(this, 0.25f, new Dictionary<string, float>() { { "MoreTween", more ? 1f : 0f } }, TweenQuad.EaseOut);
        }

        public void Kill()
        {
            if (Killing) return;
            Killing = true;
            EnterLot.Opacity = 0.99f; //force an unpressable state
            More.Opacity = 0.99f;
            GameFacade.Screens.Tween.To(this, 0.20f, new Dictionary<string, float>() { { "PanelAlpha", 0f } }, TweenQuad.EaseIn);
            GameThread.SetTimeout(() => { Parent?.Remove(this); }, 220);
        }

        private void InitLabel(UILabel label, int size, Color color)
        {
            label.CaptionStyle = label.CaptionStyle.Clone();
            label.CaptionStyle.Color = color;
            label.CaptionStyle.Size = size;
            Add(label);
        }
    }

    public class UIHouseFamilyList : UIContainer
    {
        public List<UIAvatarSelectButton> Btns = new List<UIAvatarSelectButton>();

        public UIHouseFamilyList(FAMI family, int maxWidth = 460)
        {
            PopulateList(family, maxWidth);
        }

        public void SetOpacity(float alpha)
        {
            Opacity = alpha;
            foreach (var btn in Btns)
            {
                btn.VisualAlpha = alpha;
                btn.Opacity = alpha >= 0.95f ? 1f : alpha;
            }
        }

        public void PopulateList(FAMI family, int maxWidth)
        {
            var world = new FSO.LotView.World(GameFacade.GraphicsDevice);
            world.Initialize(GameFacade.Scenes);
            var context = new VMContext(world);
            var vm = new VM(context, new VMServerDriver(new VMTS1GlobalLinkStub()), new VMNullHeadlineProvider());
            vm.Init();
            var blueprint = new Blueprint(1, 1);

            context.Blueprint = blueprint;
            context.Architecture = new VMArchitecture(1, 1, blueprint, vm.Context);

            int count = family.FamilyGUIDs.Length;
            int step = count > 1 ? Math.Min(92, Math.Max(64, (maxWidth - 80) / (count - 1))) : 92;
            int i = 0;
            foreach (var sim in family.FamilyGUIDs)
            {
                var fam = vm.Context.CreateObjectInstance(sim, LotTilePos.OUT_OF_WORLD, Direction.NORTH, true).BaseObject;
                var btn = new UIAvatarSelectButton(UIIconCache.GetObject(fam));
                btn.BlueprintStyle = true;
                btn.Opacity = 1f;
                btn.Name = fam.Name;
                btn.X = 40 + (i++) * step;
                btn.Y = 0;
                btn.DeregisterHandler();
                Btns.Add(btn);
                Add(btn);
                fam.Delete(true, vm.Context);
            }
            world.Dispose();
        }
    }
}
