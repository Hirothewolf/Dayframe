/*
This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
If a copy of the MPL was not distributed with this file, You can obtain one at
http://mozilla.org/MPL/2.0/.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using FSO.Client.UI.Framework;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Model;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework;
using FSO.HIT;

using FSO.LotView;
using FSO.SimAntics;
using FSO.LotView.Components;
using Microsoft.Xna.Framework.Input;
using FSO.LotView.Model;
using FSO.SimAntics.Primitives;
using FSO.SimAntics.NetPlay.Model.Commands;
using FSO.SimAntics.Utils;
using FSO.Common;
using FSO.Client;
using FSO.Content;
using FSO.Client.Debug;
using Simitone.Client.UI.Screens;
using FSO.LotView.RC;
using Simitone.Client.UI.Panels.LotControls;
using FSO.Client.UI.Panels.LotControls;
using FSO.UI.Panels.LotControls;
using Simitone.Client.UI.Controls;
using FSO.Files.Formats.IFF.Chunks;

namespace Simitone.Client.UI.Panels
{
    /// <summary>
    /// Generates pie menus when the player clicks on objects.
    /// </summary>
    public class UILotControl : UIContainer, ILotControl
    {
        private const uint MagicMasterSpellsGUID = 0xB6C8EF29;

        private UIMouseEventRef MouseEvt;
        public bool MouseIsOn;
        public I3DRotate Rotate { get { return World.State.Cameras.Camera3D; } }

        private UIPieMenu PieMenu;

        private bool ShowTooltip;
        private bool TipIsError;
        private Texture2D RMBCursor;

        public FSO.SimAntics.VM vm;
        public FSO.LotView.World World { get; set; }
        public VMEntity ActiveEntity { get; set; }
        public int Budget { get
            {
                return vm.TS1State.GetBudget(vm);
            }
        }
        public uint SelectedSimID
        {
            get
            {
                return (vm == null) ? 0 : vm.MyUID;
            }
        }
        public short ObjectHover;
        public bool InteractionsAvailable;
        public UIInteractionQueue Queue;

        public bool LiveMode = true;
        // Dayframe: buy/build object editing only while a buy or build mode is active. Outside Live, the Options mode also
        // has LiveMode false, and the object holder used to keep picking up and moving objects under the Options panel.
        public bool ObjectEditMode => !LiveMode && World.State.BuildMode != 0;
        public bool PanelActive = false;
        public UILotControlTouchHelper Touch;
        public UIArchTouchHelper ArchTouch;

        public int WallsMode = 1;
        public bool AutoFollowSim = false;

        private int OldMX;
        private int OldMY;
        private bool FoundMe; //if false and avatar changes, center. Should center on join lot.
        private bool SavedViewChecked;
        private bool SavedViewDone; // the saved view was applied to this lot

        // Dayframe (SPEC-CAM-01 K4/K5): an object may be centred on only if it is in the world and its tile is inside the lot.
        private bool CanCentreOn(VMEntity ent)
        {
            if (ent.Position == LotTilePos.OUT_OF_WORLD) return false;
            var arch = vm.Context.Architecture;
            var pos = ent.VisualPosition;
            return pos.X >= 0 && pos.Y >= 0 && pos.X < arch.Width && pos.Y < arch.Height;
        }

        public bool RMBScroll;
        private int RMBScrollX;
        private int RMBScrollY;

        //1 = near, 0.5 = med, 0.25 = far
        //"target" because we rescale the game target to fit this zoom level.
        public float TargetZoom = 1; 

        // NOTE: Blocking dialog system assumes that nothing goes wrong with data transmission (which it shouldn't, because we're using TCP)
        // and that the code actually blocks further dialogs from appearing while waiting for a response.
        // If we are to implement controlling multiple sims, this must be changed.
        private UIMobileDialog BlockingDialog;
        private UINeighborhoodSelectionPanel TS1NeighSelector;
        private ulong LastDialogID;

        private static uint GOTO_GUID = 0x000007C4;
        public VMEntity GotoObject;

        private Rectangle MouseCutRect = new Rectangle(-4, -4, 4, 4);
        private List<uint> CutRooms = new List<uint>();
        private HashSet<uint> LastCutRooms = new HashSet<uint>(); //final rooms, including those outside. used to detect dirty.
        private readonly HashSet<uint> ScratchCutRooms = new HashSet<uint>();
        public sbyte LastFloor = -1;
        public WorldRotation LastRotation = WorldRotation.TopLeft;
        private bool[] LastCuts; //cached roomcuts, to apply rect cut to.
        private int LastWallMode = -1; //invalidates last roomcuts
        private bool LastRectCutNotable = false; //set if the last rect cut made a noticable change to the cuts array. If true refresh regardless of new cut effect.

        public UIObjectHolder ObjectHolder;
        public UICustomLotControl CustomControl;
        public UIQueryPanel QueryPanel;
        public UIPickupPanel PickupPanel;

        /// <summary>
        /// Creates a new UILotControl instance.
        /// </summary>
        /// <param name="vm">A SimAntics VM instance.</param>
        /// <param name="World">A World instance.</param>
        public UILotControl(FSO.SimAntics.VM vm, FSO.LotView.World World)
        {
            this.vm = vm;
            this.World = World;
            
            MouseEvt = this.ListenForMouse(new Microsoft.Xna.Framework.Rectangle(0, 0,
                GlobalSettings.Default.GraphicsWidth, GlobalSettings.Default.GraphicsHeight), OnMouse);

            Queue = new UIInteractionQueue(ActiveEntity, vm);
            this.Add(Queue);

            ObjectHolder = new UIObjectHolder(vm, World, this);
            Touch = new UILotControlTouchHelper(this);
            Add(Touch);
            ArchTouch = new UIArchTouchHelper(this);
            Add(ArchTouch);
            SetupQuery();


            RMBCursor = GetTexture(0x24B00000001); //exploreanchor.bmp

            vm.OnDialog += vm_OnDialog;
            vm.OnBreakpoint += Vm_OnBreakpoint;
        }

        public void SetupQuery()
        {
            /*UIContainer parent = null;
            if (QueryPanel?.Parent?.Parent != null)
            {
                parent = QueryPanel.Parent;
            }*/

            QueryPanel = new UIQueryPanel(World);
            QueryPanel.X = 0;
            QueryPanel.Y = -114;

            PickupPanel = new UIPickupPanel();
            PickupPanel.OnResponse += (resp) =>
            {
                if (resp) ObjectHolder.SellBack(null);
                else ObjectHolder.Cancel();
            };
        }

        public override void GameResized()
        {
            base.GameResized();
            MouseEvt.Region.Width = GlobalSettings.Default.GraphicsWidth;
            MouseEvt.Region.Height = GlobalSettings.Default.GraphicsHeight;

            //SetupQuery();
        }


        private void Vm_OnBreakpoint(VMEntity entity)
        {
            if (IDEHook.IDE != null) IDEHook.IDE.IDEBreakpointHit(vm, entity);
        }

        private string BuildMagicBookText(VMDialogType type, VMEntity caller)
        {
            var masterRes = Content.Get()?.WorldObjects?.Get(MagicMasterSpellsGUID)?.Resource;
            var ingredients = masterRes?.Get<STR>(2);
            var sb = new StringBuilder();

            string ResolveIngredient(string rawId)
            {
                if (int.TryParse(rawId.Trim(), out int idx) && ingredients != null && idx > 0 && idx < ingredients.Length)
                {
                    var name = ingredients.GetString(idx)?.Trim();
                    if (!string.IsNullOrEmpty(name)) return name;
                }
                return FSO.Client.GameContent.ContentStrings.LocalizeUI("Ingredient #", "Ingrediente #") + rawId.Trim();
            }

            string FormatRecipeTriplet(string triplet)
            {
                if (string.IsNullOrWhiteSpace(triplet)) return "";
                var parts = triplet.Split(',');
                return string.Join(" + ", parts.Select(ResolveIngredient));
            }

            if (type == VMDialogType.TS1Cookbook)
            {
                var recipes = masterRes?.Get<STR>(5);
                if (recipes != null)
                {
                    for (int i = 1; i < recipes.Length; i++)
                    {
                        var combo = FormatRecipeTriplet(recipes.GetString(i));
                        if (string.IsNullOrEmpty(combo)) continue;
                        string label = null;
                        if (i >= 1 && i <= 9)
                        {
                            var candidate = FSO.Client.GameContent.ContentStrings.Tr($"@cookbook.{i}");
                            if (!string.IsNullOrEmpty(candidate) && !candidate.StartsWith("@"))
                                label = candidate;
                        }
                        if (string.IsNullOrEmpty(label))
                            label = $"{FSO.Client.GameContent.ContentStrings.Tr("Recipe #")}{i}";
                        sb.AppendLine($"• {label}: {combo}");
                    }
                }
            }
            else
            {
                var ava = caller as VMAvatar;
                bool isChild = ava != null && ava.GetPersonData(FSO.SimAntics.Model.VMPersonDataVariable.PersonsAge) < 18;
                var recipes = masterRes?.Get<STR>((ushort)(isChild ? 4 : 3));
                if (recipes != null)
                {
                    for (int i = 1; i < recipes.Length; i++)
                    {
                        var raw = recipes.GetString(i);
                        if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("50,") || raw.StartsWith("51,"))
                            continue;
                        var combo = FormatRecipeTriplet(raw);
                        if (string.IsNullOrEmpty(combo)) continue;
                        string label = null;
                        bool hasSpellKey = isChild ? (i >= 1 && i <= 9) : ((i >= 1 && i <= 11) || (i >= 13 && i <= 22));
                        if (hasSpellKey)
                        {
                            var key = isChild ? $"@spell.child.{i}" : $"@spell.adult.{i}";
                            var candidate = FSO.Client.GameContent.ContentStrings.Tr(key);
                            if (!string.IsNullOrEmpty(candidate) && !candidate.StartsWith("@"))
                                label = candidate;
                        }
                        if (string.IsNullOrEmpty(label))
                            label = $"{FSO.Client.GameContent.ContentStrings.Tr("Spell #")}{i}";
                        sb.AppendLine($"• {label}: {combo}");
                    }
                }
            }

            return sb.ToString().TrimEnd();
        }

        public static bool ShowSimanticsExceptions = true;
        void vm_OnDialog(FSO.SimAntics.Model.VMDialogInfo info)
        {
            if (info != null && ((info.DialogID == LastDialogID && info.DialogID != 0 && info.Block))) return;
            //return if same dialog as before, or not ours
            if ((info == null || info.Block) && BlockingDialog != null)
            {
                //cancel current dialog because it's no longer valid
                UIScreen.RemoveDialog(BlockingDialog);
                LastDialogID = 0;
                BlockingDialog = null;
            }
            if (info == null) return; //return if we're just clearing a dialog.

            if (!ShowSimanticsExceptions && info.Title == "SimAntics Exception!")
                return;

            var options = new UIAlertOptions
            {
                Title = info.Title,
                Message = info.Message,
                Width = 325 + (int)(info.Message.Length / 3.5f),
                Alignment = TextAlignment.Left,
                TextSize = 12
            };

            var b0Event = (info.Block) ? new ButtonClickDelegate(DialogButton0) : null;
            var b1Event = (info.Block) ? new ButtonClickDelegate(DialogButton1) : null;
            var b2Event = (info.Block) ? new ButtonClickDelegate(DialogButton2) : null;

            VMDialogType type = (info.Operand == null) ? VMDialogType.Message : info.Operand.Type;

            switch (type)
            {
                default:
                case VMDialogType.Message:
                    options.Buttons = new UIAlertButton[] { new UIAlertButton(UIAlertButtonType.OK, b0Event, info.Yes) };
                    break;
                case VMDialogType.TS1Spellbook:
                case VMDialogType.TS1Cookbook:
                    var bookText = BuildMagicBookText(type, info.Caller);
                    options.Title = type == VMDialogType.TS1Cookbook
                        ? FSO.Client.GameContent.ContentStrings.LocalizeUI("Cookbook Recipes", "Receitas do Livro de Culinária")
                        : FSO.Client.GameContent.ContentStrings.LocalizeUI("Spellbook Charms & Spells", "Feitiços e Encantos do Livro de Magia");
                    options.Message = string.IsNullOrEmpty(bookText)
                        ? FSO.Client.GameContent.ContentStrings.LocalizeUI("No recipes available.", "Nenhuma receita disponível.")
                        : bookText;
                    options.Width = 480;
                    options.TextSize = 11;
                    options.Buttons = new UIAlertButton[] { new UIAlertButton(UIAlertButtonType.OK, b0Event, info.Yes) };
                    break;
                case VMDialogType.YesNo:
                    options.Buttons = new UIAlertButton[]
                    {
                        new UIAlertButton(UIAlertButtonType.Yes, b0Event, info.Yes),
                        new UIAlertButton(UIAlertButtonType.No, b1Event, info.No),
                    };
                    break;
                case VMDialogType.YesNoCancel:
                    options.Buttons = new UIAlertButton[]
                    {
                        new UIAlertButton(UIAlertButtonType.Yes, b0Event, info.Yes),
                        new UIAlertButton(UIAlertButtonType.No, b1Event, info.No),
                        new UIAlertButton(UIAlertButtonType.Cancel, b2Event, info.Cancel),
                    };
                    break;
                case VMDialogType.TextEntry:
                    options.Buttons = new UIAlertButton[] { new UIAlertButton(UIAlertButtonType.OK, b0Event, info.Yes) };
                    options.TextEntry = true;
                    break;
                case VMDialogType.NumericEntry:
                    if (!vm.TS1) goto case VMDialogType.TextEntry;
                    else goto case VMDialogType.TS1Neighborhood;
                case VMDialogType.TS1Vacation:
                case VMDialogType.TS1Neighborhood:
                case VMDialogType.TS1StudioTown:
                case VMDialogType.TS1Magictown:
                    var regionMode = (ushort)VMDialogPrivateStrings.TypeToNeighID[type];
                    var screen = (TS1GameScreen)Parent;
                    // DF-UI-07: dissolve cleanly into the destination travel map and hide the live-mode Frontend (UCP + panel arrow) underneath.
                    UITravelTransition.Run(regionMode, () =>
                    {
                        if (TS1NeighSelector != null)
                        {
                            TS1NeighSelector.CloseHouseSelectImmediate();
                            screen.Remove(TS1NeighSelector);
                        }
                        TS1NeighSelector = new UINeighborhoodSelectionPanel(regionMode);
                        screen.Add(TS1NeighSelector);
                        screen.Bg.Visible = true;
                        screen.LotControl.Visible = false;
                        if (screen.Frontend != null) screen.Frontend.Visible = false;
                        TS1NeighSelector.RefuseOccupiedVacationLots = true; // Dayframe (SPEC-TRAVEL-01 T6)
                        TS1NeighSelector.RefuseResidentialMagicTownLots = true; // Dayframe (SPEC-TRAVEL-01 M2)
                        TS1NeighSelector.OnHouseSelect += HouseSelected;
                    }, 0.25f);
                    return;
                case VMDialogType.TS1PhoneBook:
                    var phone = new UICallNeighborAlert(((VMAvatar)info.Caller).GetPersonData(FSO.SimAntics.Model.VMPersonDataVariable.NeighborId), vm);
                    BlockingDialog = phone;
                    UIScreen.GlobalShowDialog(phone, true);
                    phone.OnResult += (result) =>
                    {
                        vm.SendCommand(new VMNetDialogResponseCmd
                        {
                            ActorUID = info.Caller.PersistID,
                            ResponseCode = (byte)((result > 0) ? 1 : 0),
                            ResponseText = result.ToString()
                        });
                        BlockingDialog = null;
                    };
                    return;

                case VMDialogType.TS1PetChoice:
                case VMDialogType.TS1Clothes:
                    var ts1categories = new string[] { "b", "f", "s", "l", "w", "h" };
                    var pet = type == VMDialogType.TS1PetChoice;
                    var stackObj = info.Caller.Thread.Stack.Last().StackObject;
                    
                    var skin = new UISelectSkinAlert(pet?null:(info.Caller as VMAvatar), pet?((stackObj as VMAvatar).IsCat?"cat":"dog"):ts1categories[info.Caller.Thread.TempRegisters[0]], vm);
                    BlockingDialog = skin;
                    UIScreen.GlobalShowDialog(skin, true);
                    skin.OnResult += (result) =>
                    {
                        vm.SendCommand(new VMNetDialogResponseCmd
                        {
                            ActorUID = info.Caller.PersistID,
                            ResponseCode = (byte)((result > -1)?1:0),
                            ResponseText = result.ToString()
                        });
                        BlockingDialog = null;
                    };
                    return;
            }

            var alert = new UIMobileAlert(options);

            UIScreen.GlobalShowDialog(alert, true);

            if (info.Block)
            {
                BlockingDialog = alert;
                LastDialogID = info.DialogID;
            }

            var entity = info.Icon;
            if (entity is VMGameObject)
            {
                var objects = entity.MultitileGroup.Objects;
                ObjectComponent[] objComps = new ObjectComponent[objects.Count];
                for (int i = 0; i < objects.Count; i++)
                {
                    objComps[i] = (ObjectComponent)objects[i].WorldUI;
                }
                var thumb = World.GetObjectThumb(objComps, entity.MultitileGroup.GetBasePositions(), GameFacade.GraphicsDevice);
                alert.SetIcon(thumb, 256, 256);
            }
        }

        private void HouseSelected(int house)
        {
            // Dayframe: in TS1 the answer goes to the VM's blocking dialog, whoever is selected; a selection made with no
            // selected Sim used to be dropped and left the map open.
            if (TS1NeighSelector == null) return;
            var screen = (TS1GameScreen)Parent;
            var actorUid = ActiveEntity?.PersistID ?? vm.MyUID;
            var oldVm = vm;

            if (house > 0 && UITravelTransition.Enabled)
            {
                // DF-UI-07: start the Dayframe dissolve immediately over the travel map and hold it until the new lot finishes loading,
                // avoiding any flash of the old residential lot or late transition pop-in.
                var targetIcon = UITravelTransition.IconForRegion(UITravelTransition.RegionOfLot(house));
                UITravelTransition.RunUntil(targetIcon, () =>
                {
                    if (TS1NeighSelector != null)
                    {
                        TS1NeighSelector.CloseHouseSelectImmediate();
                        screen.Remove(TS1NeighSelector);
                        TS1NeighSelector = null;
                    }
                    oldVm.SendCommand(new VMNetDialogResponseCmd
                    {
                        ActorUID = actorUid,
                        ResponseCode = 1,
                        ResponseText = house.ToString()
                    });
                },
                () => screen.vm != oldVm || TS1NeighSelector != null,
                () =>
                {
                    if (screen.vm == oldVm && TS1NeighSelector == null)
                    {
                        screen.Bg.Visible = false;
                        Visible = true;
                        if (screen.Frontend != null) screen.Frontend.Visible = true;
                    }
                }, 0.25f, 4.0f);
                return;
            }

            TS1NeighSelector.CloseHouseSelectImmediate();
            vm.SendCommand(new VMNetDialogResponseCmd
            {
                ActorUID = actorUid,
                ResponseCode = (byte)((house > 0) ? 1 : 0),
                ResponseText = house.ToString()
            });
            screen.Remove(TS1NeighSelector);
            TS1NeighSelector = null;
            // Dayframe: show the lot again. A lot switch replaces it anyway; if the trip does not happen (the map is asked
            // for again, or the travel tree stops) the lot no longer stays hidden behind the neighbourhood background.
            screen.Bg.Visible = false;
            Visible = true;
            if (screen.Frontend != null) screen.Frontend.Visible = true;
        }

        private void DialogButton0(UIElement button) { DialogResponse(0); }
        private void DialogButton1(UIElement button) { DialogResponse(1); }
        private void DialogButton2(UIElement button) { DialogResponse(2); }

        private void DialogResponse(byte code)
        {
            if (BlockingDialog == null || !(BlockingDialog is UIMobileAlert)) return;
            BlockingDialog.Close();
            var ma = (UIMobileAlert)BlockingDialog;
            LastDialogID = 0;
            vm.SendCommand(new VMNetDialogResponseCmd
            {
                ResponseCode = code,
                ResponseText = (ma.ResponseText == null) ? "" : ma.ResponseText
            });
            BlockingDialog = null;
        }

        /// <summary>
        /// SPEC-BETA2 (F1): Android Back on a lot VM blocking dialog must resolve the dialog through the same
        /// response path as its buttons — removing only the UI would leave the VM blocked forever (simulation
        /// soft-lock: speed stuck at the blocking value, clock frozen). Sends the least-committal answer
        /// (Cancel &gt; No &gt; first button). Returns false when there is no blocking dialog, or it is not the
        /// topmost open dialog, so the caller can fall back to closing the topmost popup normally.
        /// </summary>
        public bool TryCancelBlockingDialog(Func<UIElement, bool> isTopDialog)
        {
            if (BlockingDialog == null) return false;
            if (isTopDialog != null && !isTopDialog(BlockingDialog)) return false;

            if (BlockingDialog is UIMobileAlert alert)
            {
                DialogResponse(GetLeastCommittalResponseCode(alert));
                return true;
            }
            if (BlockingDialog is UICallNeighborAlert phone)
            {
                phone.CancelFromBack();
                return true;
            }
            if (BlockingDialog is UISelectSkinAlert skin)
            {
                skin.CancelFromBack();
                return true;
            }
            return false;
        }

        /// <summary>
        /// Maps the dialog's button set to the response code the VM treats as the least-committal answer:
        /// Cancel (code 2) for YesNoCancel, No (code 1) for YesNo, and the single OK button otherwise.
        /// </summary>
        private static byte GetLeastCommittalResponseCode(UIMobileAlert alert)
        {
            if (alert.ButtonMap.ContainsKey(UIAlertButtonType.Cancel)) return 2;
            if (alert.ButtonMap.ContainsKey(UIAlertButtonType.No)) return 1;
            return 0;
        }

        private void OnMouse(UIMouseEventType type, UpdateState state)
        {
            if (!vm.Ready) return;

            if (type == UIMouseEventType.MouseOver)
            {
                if (QueryPanel.Mode == 1) QueryPanel.SetShown(false);
                MouseIsOn = true;
            }
            else if (type == UIMouseEventType.MouseOut)
            {
                MouseIsOn = false;
                GameFacade.Cursor.SetCursor(CursorType.Normal);
                Tooltip = null;
            }
            else if (type == UIMouseEventType.MouseDown)
            {
                if (!FSOEnvironment.SoftwareKeyboard)
                {
                    if (!LiveMode)
                    {
                        if (!ObjectEditMode) return;
                        if (CustomControl != null) CustomControl.MouseDown(state);
                        else ObjectHolder.MouseDown(state);
                        return;
                    }
                }
                Touch.MiceDown.Add(state.CurrentMouseID);
            }
            else if (type == UIMouseEventType.MouseUp)
            {
                Touch.MiceDown.Remove(state.CurrentMouseID);
                if (!FSOEnvironment.SoftwareKeyboard)
                {
                    if (!LiveMode)
                    {
                        if (!ObjectEditMode) return;
                        if (CustomControl != null) CustomControl.MouseUp(state);
                        else ObjectHolder.MouseUp(state);
                        return;
                    }
                }
                state.UIState.TooltipProperties.Show = false;
                state.UIState.TooltipProperties.Opacity = 0;
                ShowTooltip = false;
                TipIsError = false;
            }
        }

        public void SimulateMD(UpdateState state)
        {
            if (CustomControl != null) CustomControl.MouseDown(state);
            else ObjectHolder.MouseDown(state);
        }

        public void SimulateMU(UpdateState state)
        {
            if (CustomControl != null) CustomControl.MouseUp(state);
            else ObjectHolder.MouseUp(state);
        }

        public void AddModifier(UILotControlModifiers mod)
        {
            if (CustomControl != null)
                CustomControl.Modifiers |= mod;
        }

        public void RemoveModifier(UILotControlModifiers mod)
        {
            if (CustomControl != null)
                CustomControl.Modifiers &= ~mod;
        }

        public void ShowPieMenu(Point pt, UpdateState state)
        {
            if (!LiveMode)
            {
                /*
                if (CustomControl != null) CustomControl.MouseDown(state);
                else ObjectHolder.MouseDown(state);
                */
                if (FSOEnvironment.SoftwareKeyboard && ObjectHolder.Holding == null)
                {
                    ObjectHolder.MouseDown(state);
                }
                return;
            }
            if (PieMenu == null && ActiveEntity != null)
            {
                VMEntity obj;
                //get new pie menu, make new pie menu panel for it
                var tilePos = World.EstTileAtPosWithScroll(new Vector2(pt.X, pt.Y));

                LotTilePos targetPos = LotTilePos.FromBigTile((short)tilePos.X, (short)tilePos.Y, World.State.Level);
                if (vm.Context.SolidToAvatars(targetPos).Solid) targetPos = LotTilePos.OUT_OF_WORLD;

                GotoObject.SetPosition(targetPos, Direction.NORTH, vm.Context);

                var newHover = World.GetObjectIDAtScreenPos(pt.X, pt.Y, GameFacade.GraphicsDevice);

                ObjectHover = newHover;

                bool objSelected = ObjectHover > 0;
                if (objSelected || (GotoObject.Position != LotTilePos.OUT_OF_WORLD && ObjectHover <= 0))
                {
                    if (objSelected)
                    {
                        obj = vm.GetObjectById(ObjectHover);
                    }
                    else
                    {
                        obj = GotoObject;
                    }
                    if (obj is VMAvatar && state.CtrlDown)
                    {
                        //debug switch to avatar
                        vm.SendCommand(new VMNetChangeControlCmd()
                        {
                            TargetID = obj.ObjectID
                        });
                    }
                    else if (obj != null)
                    {
                        obj = obj.MultitileGroup.GetInteractionGroupLeader(obj);
                        if (obj is VMGameObject && ((VMGameObject)obj).Disabled > 0)
                        {
                            var flags = ((VMGameObject)obj).Disabled;

                            if ((flags & VMGameObjectDisableFlags.ForSale) > 0)
                            {
                                //for sale
                                var retailPrice = obj.MultitileGroup.Price; //wrong... should get this from catalog
                                var salePrice = obj.MultitileGroup.SalePrice;
                                var numCulture = FSO.Client.GameContent.ContentStrings.Locale.NumberCulture;
                                ShowErrorTooltip(state, 22, true, "$" + retailPrice.ToString("##,#0", numCulture), "$" + salePrice.ToString("##,#0", numCulture));
                            }
                            else if ((flags & VMGameObjectDisableFlags.LotCategoryWrong) > 0)
                                ShowErrorTooltip(state, 21, true); //category wrong
                            else if ((flags & VMGameObjectDisableFlags.TransactionIncomplete) > 0)
                                ShowErrorTooltip(state, 27, true); //transaction not yet complete
                            else if ((flags & VMGameObjectDisableFlags.ObjectLimitExceeded) > 0)
                                ShowErrorTooltip(state, 24, true); //object is temporarily disabled... todo: something more helpful
                            else if ((flags & VMGameObjectDisableFlags.PendingRoommateDeletion) > 0)
                                ShowErrorTooltip(state, 16, true); //pending roommate deletion
                        }
                        else
                        {
                            var menu = obj.GetPieMenu(vm, ActiveEntity, false, true);
                            if (menu.Count != 0)
                            {
                                HITVM.Get().PlaySoundEvent(UISounds.PieMenuAppear);
                                PieMenu = new UIPieMenu(menu, obj, ActiveEntity, this);
                                this.Add(PieMenu);
                                PieMenu.X = pt.X / FSOEnvironment.DPIScaleFactor;
                                PieMenu.Y = pt.Y / FSOEnvironment.DPIScaleFactor;
                                PieMenu.UpdateHeadPosition(pt.X, pt.Y);
                            }
                        }
                    }

                }
                else
                {
                    ShowErrorTooltip(state, 0, true);
                }
            }
            else
            {
                if (PieMenu != null) PieMenu.RemoveSimScene();
                this.Remove(PieMenu);
                PieMenu = null;
            }
        }

        private void ShowErrorTooltip(UpdateState state, uint id, bool playSound, params string[] args)
        {
            if (playSound) HITVM.Get().PlaySoundEvent(UISounds.Error);
            state.UIState.TooltipProperties.Show = true;
            state.UIState.TooltipProperties.Color = Color.Black;
            state.UIState.TooltipProperties.Opacity = 1;
            state.UIState.TooltipProperties.Position = new Vector2(state.MouseState.X,
                state.MouseState.Y);
            state.UIState.Tooltip = GameFacade.Strings.GetString("159", id.ToString(), args);
            state.UIState.TooltipProperties.UpdateDead = false;
            ShowTooltip = true;
            TipIsError = true;
        }

        public void ClosePie()
        {
            if (PieMenu != null)
            {
                PieMenu.RemoveSimScene();
                Queue.PieMenuClickPos = PieMenu.Position;
                this.Remove(PieMenu);
                PieMenu = null;
            }
        }

        public override Rectangle GetBounds()
        {
            return new Rectangle(0, 0, GlobalSettings.Default.GraphicsWidth, GlobalSettings.Default.GraphicsHeight);
        }

        public void LiveModeUpdate(UpdateState state, bool scrolled)
        {
            if (MouseIsOn && !RMBScroll && ActiveEntity != null && !FSOEnvironment.SoftwareKeyboard)
            {

                if (state.MouseState.X != OldMX || state.MouseState.Y != OldMY)
                {
                    OldMX = state.MouseState.X;
                    OldMY = state.MouseState.Y;
                    var newHover = World.GetObjectIDAtScreenPos(state.MouseState.X, state.MouseState.Y, GameFacade.GraphicsDevice);

                    if (ObjectHover != newHover)
                    {
                        ObjectHover = newHover;
                        if (ObjectHover > 0)
                        {
                            var obj = vm.GetObjectById(ObjectHover);
                            if (obj != null)
                            {
                                var menu = obj.GetPieMenu(vm, ActiveEntity, false, true);
                                InteractionsAvailable = (menu.Count > 0);
                            }
                        }
                    }

                    if (!TipIsError) ShowTooltip = false;
                    if (ObjectHover > 0)
                    {
                        var obj = vm.GetObjectById(ObjectHover);
                        if (!TipIsError && obj != null)
                        {
                            if (obj is VMAvatar)
                            {
                                state.UIState.TooltipProperties.Show = true;
                                state.UIState.TooltipProperties.Color = Color.Black;
                                state.UIState.TooltipProperties.Opacity = 1;
                                state.UIState.TooltipProperties.Position = new Vector2(state.MouseState.X,
                                    state.MouseState.Y);
                                state.UIState.Tooltip = GetAvatarString(obj as VMAvatar);
                                state.UIState.TooltipProperties.UpdateDead = false;
                                ShowTooltip = true;
                            }
                            else if (((VMGameObject)obj).Disabled > 0)
                            {
                                var flags = ((VMGameObject)obj).Disabled;
                                if ((flags & VMGameObjectDisableFlags.ForSale) > 0)
                                {
                                    //for sale
                                    //try to get catalog price
                                    var guid = obj.MasterDefinition?.GUID ?? obj.Object.OBJ.GUID;
                                    var item = Content.Get().WorldCatalog.GetItemByGUID(guid);

                                    var retailPrice = (int?)(item?.Price) ?? obj.MultitileGroup.Price;
                                    var salePrice = obj.MultitileGroup.SalePrice;
                                    var numCulture = FSO.Client.GameContent.ContentStrings.Locale.NumberCulture;
                                    ShowErrorTooltip(state, 22, false, "$" + retailPrice.ToString("##,#0", numCulture), "$" + salePrice.ToString("##,#0", numCulture));
                                    TipIsError = false;
                                }
                            }

                        }
                    }
                    if (!ShowTooltip)
                    {
                        state.UIState.TooltipProperties.Show = false;
                        state.UIState.TooltipProperties.Opacity = 0;
                    }
                }
            }
            else
            {
                ObjectHover = 0;
            }

            if (!scrolled)
            { //set cursor depending on interaction availability
                CursorType cursor;

                if (PieMenu == null && MouseIsOn)
                {
                    if (ObjectHover == 0)
                    {
                        cursor = CursorType.LiveNothing;
                    }
                    else
                    {
                        if (InteractionsAvailable)
                        {
                            if (vm.GetObjectById(ObjectHover) is VMAvatar) cursor = CursorType.LivePerson;
                            else cursor = CursorType.LiveObjectAvail;
                        }
                        else
                        {
                            cursor = CursorType.LiveObjectUnavail;
                        }
                    }
                }
                else
                {

                    cursor = CursorType.Normal;
                }

                CursorManager.INSTANCE.SetCursor(cursor);
            }

        }

        private string GetAvatarString(VMAvatar ava)
        {
            return ava.ToString();
        }

        public void RefreshCut()
        {
            LastFloor = -1;
            LastWallMode = -1;

            if (vm.Context.Blueprint != null && LastCuts != null)
            {
                vm.Context.Blueprint.Cutaway = LastCuts;
                vm.Context.Blueprint.Changes.SetFlag(BlueprintGlobalChanges.WALL_CUT_CHANGED);
            }

            //MouseCutRect = new Rectangle(0,0,0,0);
        }

        // Dayframe: unified zoom API shared by mouse wheel, pinch-snap, +/- HUD buttons and keyboard shortcuts.
        public static readonly float[] DiscreteZoomLevels = { 0.25f, 0.5f, 1f };

        public bool Is3DCamera => World?.State?.Cameras?.ActiveType == FSO.LotView.Utils.Camera.CameraControllerType._3D;

        public int GetDiscreteZoomIndex()
        {
            int bestIdx = 2;
            float bestDist = float.MaxValue;
            for (int i = 0; i < DiscreteZoomLevels.Length; i++)
            {
                float d = Math.Abs(TargetZoom - DiscreteZoomLevels[i]);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        public bool CanZoomIn()
        {
            if (Is3DCamera) return TargetZoom < 2f - 0.01f;
            return GetDiscreteZoomIndex() < DiscreteZoomLevels.Length - 1;
        }

        public bool CanZoomOut()
        {
            if (Is3DCamera) return TargetZoom > 0.25f + 0.01f;
            return GetDiscreteZoomIndex() > 0;
        }

        public void AdjustZoom3D(float delta)
        {
            TargetZoom = Math.Max(0.25f, Math.Min(2f, TargetZoom + delta));
        }

        private bool SyncingScreenZoom;

        public void SetDiscreteZoom(int index)
        {
            index = Math.Max(0, Math.Min(DiscreteZoomLevels.Length - 1, index));
            TargetZoom = DiscreteZoomLevels[index];
            var targ = index == 0 ? WorldZoom.Far : (index == 1 ? WorldZoom.Medium : WorldZoom.Near);
            if (World != null)
            {
                World.BackbufferScale = 1f;
                if (World.State.Zoom != targ) World.State.Zoom = targ;
            }
            LastZoom = targ;

            // Keep TS1GameScreen.ZoomLevel (1=Near, 2=Medium, 3=Far) in sync with 2D discrete zoom.
            if (!SyncingScreenZoom && Parent is TS1GameScreen screen)
            {
                int screenLevel = 3 - index;
                if (screen.ZoomLevel != screenLevel)
                {
                    SyncingScreenZoom = true;
                    try
                    {
                        screen.ZoomLevel = screenLevel;
                        TargetZoom = DiscreteZoomLevels[index];
                        if (World != null) World.BackbufferScale = 1f;
                        LastZoom = targ;
                    }
                    finally
                    {
                        SyncingScreenZoom = false;
                    }
                }
            }
        }

        public void StepZoom(int delta)
        {
            if (delta == 0) return;
            if (Is3DCamera)
            {
                AdjustZoom3D(Math.Sign(delta) * 0.2f);
            }
            else
            {
                SetDiscreteZoom(GetDiscreteZoomIndex() + Math.Sign(delta));
            }
        }

        public void SetTargetZoom(WorldZoom zoom)
        {
            switch (zoom)
            {
                case WorldZoom.Near:
                    TargetZoom = 1f; break;
                case WorldZoom.Medium:
                    TargetZoom = 0.5f; break;
                case WorldZoom.Far:
                    TargetZoom = 0.25f; break;
            }
            if (World != null) World.BackbufferScale = 1f;
            LastZoom = zoom;
        }

        public override void Draw(UISpriteBatch batch)
        {
            //DrawLocalTexture(batch, World.State.Light.LightMap, new Rectangle(0,0, World.State.Light.LightMap.Width/3, World.State.Light.LightMap.Height/2), new Vector2());
            if (RMBScroll)
            {
                DrawLocalTexture(batch, RMBCursor, new Vector2(RMBScrollX - RMBCursor.Width / 2, RMBScrollY - RMBCursor.Height / 2));
            }
            base.Draw(batch);
        }

        private WorldZoom LastZoom;
        public override void Update(UpdateState state)
        {
            base.Update(state);

            if (!vm.Ready || vm.Context.Architecture == null) return;

            //handling smooth scaled zoom
            var camType = World.State.Cameras.ActiveType;
            Touch._3D = camType != FSO.LotView.Utils.Camera.CameraControllerType._2D;
            if (World.State.Cameras.ActiveType == FSO.LotView.Utils.Camera.CameraControllerType._3D)
            {
                if (World.BackbufferScale != 1) World.BackbufferScale = 1;
                var s3d = World.State.Cameras.Camera3D;
                if (TargetZoom < -0.25f)
                {
                    TargetZoom -= (TargetZoom - 0.25f) * (1f - (float)Math.Pow(0.975f, 60f / FSOEnvironment.RefreshRate));
                }
                s3d.Zoom3D += ((9.75f - (TargetZoom - 0.25f) * 5.7f) - s3d.Zoom3D) / 10;
            }
            else if (World.State.Cameras.ActiveType == FSO.LotView.Utils.Camera.CameraControllerType._2D)
            {
                if (World.State.Zoom != LastZoom)
                {
                    //zoom has been changed by something else. inherit the value
                    SetTargetZoom(World.State.Zoom);
                    LastZoom = World.State.Zoom;
                }

                float BaseScale;
                WorldZoom targetZoom;
                if (TargetZoom < 0.5f)
                {
                    targetZoom = WorldZoom.Far;
                    BaseScale = 0.25f;
                }
                else if (TargetZoom < 1f)
                {
                    targetZoom = WorldZoom.Medium;
                    BaseScale = 0.5f;
                }
                else
                {
                    targetZoom = WorldZoom.Near;
                    BaseScale = 1f;
                }
                var ratio = TargetZoom / BaseScale;
                World.BackbufferScale = Math.Abs(ratio - 1f) < 0.0001f ? 1f : ratio;
                if (World.State.Zoom != targetZoom)
                {
                    World.State.Zoom = targetZoom;
                }
                LastZoom = targetZoom;
                if (!SyncingScreenZoom && Parent is TS1GameScreen zoomScreen)
                {
                    int expectedScreenZoom = 4 - (int)targetZoom;
                    if (expectedScreenZoom >= 1 && expectedScreenZoom <= 3 && zoomScreen.ZoomLevel != expectedScreenZoom)
                    {
                        float savedTarget = TargetZoom;
                        float savedScale = World.BackbufferScale;
                        SyncingScreenZoom = true;
                        try
                        {
                            zoomScreen.ZoomLevel = expectedScreenZoom;
                            TargetZoom = savedTarget;
                            World.BackbufferScale = savedScale;
                            LastZoom = targetZoom;
                        }
                        finally
                        {
                            SyncingScreenZoom = false;
                        }
                    }
                }
                WorldConfig.Current.SmoothZoom = false;
            }
            
            if (ActiveEntity == null || ActiveEntity.Dead || ActiveEntity.PersistID != SelectedSimID)
            {
                ActiveEntity = vm.Entities.FirstOrDefault(x => x is VMAvatar && x.PersistID == SelectedSimID); //try and hook onto a sim if we have none selected.
                //if (ActiveEntity == null) ActiveEntity = vm.Entities.FirstOrDefault(x => x is VMAvatar);

                Queue.QueueOwner = ActiveEntity;
            }

            // Dayframe (SPEC-CAM-02 V8): apply the view saved in the house file once, when the lot is ready.
            // When it was applied the first centre on the selected Sim is skipped (FoundMe).
            if (!SavedViewChecked)
            {
                SavedViewChecked = true;
                var savedView = vm.TS1State?.SavedView;
                if (savedView.HasValue && Parent is TS1GameScreen ts1Screen && ts1Screen.ApplySavedView(savedView.Value))
                {
                    FoundMe = true;
                    SavedViewDone = true;
                }
            }

            // Dayframe (SPEC-CAM-01 K5/K4): the first centre waits until the Sim is in the world and
            // inside the lot, and is retried every frame (the Sim may still be in a balloon/car).
            if (!FoundMe && ActiveEntity != null && CanCentreOn(ActiveEntity))
            {
                vm.Context.World.State.CenterTile = new Vector2(ActiveEntity.VisualPosition.X, ActiveEntity.VisualPosition.Y);
                vm.Context.World.State.ScrollAnchor = null;
                FoundMe = true;
            }

            if (AutoFollowSim && ActiveEntity != null && !RMBScroll && (Touch == null || !Touch.IsDragging) && CanCentreOn(ActiveEntity))
            {
                var target = new Vector2(ActiveEntity.VisualPosition.X, ActiveEntity.VisualPosition.Y);
                var cur = vm.Context.World.State.CenterTile;
                var diff = target - cur;
                if (diff.LengthSquared() > 0.001f)
                {
                    vm.Context.World.State.CenterTile = Vector2.Lerp(cur, target, 0.08f);
                }
            }

            // Dayframe (SPEC-CAM-01 K3): the camera centre stays within [1, size - 2] on both axes.
            {
                var arch = vm.Context.Architecture;
                var centre = vm.Context.World.State.CenterTile;
                var clamped = new Vector2(
                    Math.Max(1f, Math.Min(arch.Width - 2f, centre.X)),
                    Math.Max(1f, Math.Min(arch.Height - 2f, centre.Y)));
                if (clamped != centre) vm.Context.World.State.CenterTile = clamped;
            }

            if (GotoObject == null) GotoObject = vm.Context.CreateObjectInstance(GOTO_GUID, LotTilePos.OUT_OF_WORLD, Direction.NORTH, true).Objects[0];


            // Dayframe (DF-UI-08): procedural faceted flat-gold downward chevron (▼) above the selected Sim, replacing arrow.fsom.
            var plumb = Simitone.Client.UI.Model.DayframeHeadMarker.GetChevron(GameFacade.GraphicsDevice);
            foreach (VMAvatar avatar in vm.Context.ObjectQueries.Avatars)
            {
                if (avatar.Avatar == null) continue;
                var isActive = (avatar == ActiveEntity);
                if ((avatar.Avatar.HeadObject == plumb) != isActive)
                {
                    avatar.Avatar.HeadObject = (avatar == ActiveEntity) ? plumb : null;
                    avatar.Avatar.HeadObjectSpeedyVel = 0.2f;
                }
                avatar.Avatar.HeadObjectRotation += 3f / FSOEnvironment.RefreshRate;
                if (isActive)
                {
                    avatar.Avatar.HeadObjectRotation += avatar.Avatar.HeadObjectSpeedyVel;
                    avatar.Avatar.HeadObjectSpeedyVel *= 0.98f;
                } else if (avatar.GetValue(FSO.SimAntics.Model.VMStackObjectVariable.Category) == 87)
                {
                    avatar.Avatar.HeadObject = Simitone.Client.UI.Model.DayframeHeadMarker.GetCelebrityStar(GameFacade.GraphicsDevice);
                }
            }
            /*
            if (ActiveEntity != null && BlockingDialog != null)
            {
                //are we still waiting on a blocking dialog? if not, cancel.
                if (ActiveEntity.Thread != null && (ActiveEntity.Thread.BlockingState == null || !(ActiveEntity.Thread.BlockingState is VMDialogResult)))
                {
                    BlockingDialog.Close();
                    LastDialogID = 0;
                    BlockingDialog = null;
                }
            }*/

            if (Visible)
            {
                if (ShowTooltip) state.UIState.TooltipProperties.UpdateDead = false;

                bool scrolled = false;

                World.State.Cameras.CameraFirstPerson.CaptureMouse = true;

                if (RMBScroll)
                {
                    World.State.ScrollAnchor = null;
                    Vector2 scrollBy = new Vector2();
                    if (state.TouchMode)
                    {
                        scrollBy = new Vector2(RMBScrollX - state.MouseState.X, RMBScrollY - state.MouseState.Y);
                        RMBScrollX = state.MouseState.X;
                        RMBScrollY = state.MouseState.Y;
                        scrollBy /= 128f;
                        scrollBy /= FSOEnvironment.DPIScaleFactor;
                    }
                    else
                    {
                        scrollBy = new Vector2(state.MouseState.X - RMBScrollX, state.MouseState.Y - RMBScrollY);
                        scrollBy *= 0.0005f;

                        var angle = (Math.Atan2(state.MouseState.X - RMBScrollX, (RMBScrollY - state.MouseState.Y) * 2) / Math.PI) * 4;
                        angle += 8;
                        angle %= 8;

                        CursorType type = CursorType.ArrowUp;
                        switch ((int)Math.Round(angle))
                        {
                            case 0: type = CursorType.ArrowUp; break;
                            case 1: type = CursorType.ArrowUpRight; break;
                            case 2: type = CursorType.ArrowRight; break;
                            case 3: type = CursorType.ArrowDownRight; break;
                            case 4: type = CursorType.ArrowDown; break;
                            case 5: type = CursorType.ArrowDownLeft; break;
                            case 6: type = CursorType.ArrowLeft; break;
                            case 7: type = CursorType.ArrowUpLeft; break;
                        }
                        GameFacade.Cursor.SetCursor(type);
                    }
                    World.Scroll(scrollBy * (60f / FSOEnvironment.RefreshRate));
                    scrolled = true;
                }
                if (MouseIsOn)
                {
                    if (state.MouseState.RightButton == ButtonState.Pressed)
                    {
                        if (RMBScroll == false)
                        {
                            RMBScroll = true;
                            RMBScrollX = state.MouseState.X;
                            RMBScrollY = state.MouseState.Y;
                        }
                    }
                    else
                    {
                        if (!scrolled && GlobalSettings.Default.EdgeScroll && !state.TouchMode) scrolled = World.TestScroll(state);
                    }
                }

                if (state.MouseState.RightButton != ButtonState.Pressed)
                {
                    if (RMBScroll) GameFacade.Cursor.SetCursor(CursorType.Normal);
                    RMBScroll = false;
                }

                if (!LiveMode && PieMenu != null)
                {
                    PieMenu.RemoveSimScene();
                    this.Remove(PieMenu);
                    PieMenu = null;
                }

                if (state.NewKeys.Contains(Keys.F11))
                {
                    var utils = new FSO.SimAntics.Test.CollisionTestUtils();
                    utils.VerifyAllCollision(vm);
                }

                if (state.NewKeys.Contains(Keys.F8))
                {
                    UIMobileAlert alert = null;
                    alert = new UIMobileAlert(new UIAlertOptions()
                    {
                        Title = FSO.Client.GameContent.ContentStrings.LocalizeUI("Debug Lot Thumbnail", "Miniatura do Lote (Debug)"),
                        Message = FSO.Client.GameContent.ContentStrings.LocalizeUI("Arch Value: ", "Valor Arquitetônico: ") + VMArchitectureStats.GetArchValue(vm.Context.Architecture),
                        Buttons = UIAlertButton.Ok((btn) => UIScreen.RemoveDialog(alert))
                    });
                    Texture2D roofless = null;
                    var thumb = World.GetLotThumb(GameFacade.GraphicsDevice, (tex) => roofless = FSO.Common.Utils.TextureUtils.Decimate(tex, GameFacade.GraphicsDevice, 2, false));
                    thumb = FSO.Common.Utils.TextureUtils.Decimate(thumb, GameFacade.GraphicsDevice, 2, false);
                    alert.SetIcon(thumb, thumb.Width, thumb.Height);
                    UIScreen.GlobalShowDialog(alert, true);
                }
                if (LiveMode) LiveModeUpdate(state, scrolled);
                else if (!ObjectEditMode) { } // Options: no object editing
                else if (CustomControl != null)
                {
                    if (FSOEnvironment.SoftwareKeyboard)
                        CustomControl.MousePosition = new Point(
                            (int)(UIScreen.Current.ScreenWidth * FSOEnvironment.DPIScaleFactor / 2f),
                            (int)(UIScreen.Current.ScreenHeight * FSOEnvironment.DPIScaleFactor / 2f));
                    else
                    {
                        CustomControl.Modifiers = 0;
                        if (state.CtrlDown) CustomControl.Modifiers |= UILotControlModifiers.CTRL;
                        if (state.ShiftDown) CustomControl.Modifiers |= UILotControlModifiers.SHIFT;
                        CustomControl.MousePosition = state.MouseState.Position;
                    }
                    CustomControl.Update(state, scrolled);
                }
                else ObjectHolder.Update(state, scrolled);

                //set cutaway around mouse
                UpdateCutaway(state);

                if (RMBScrollX == int.MinValue) Dummy(); //cannon fodder for mono AOT compilation: never called but gives these constructors a meaning in life
            }
        }

        private void Dummy()
        {
            CustomControl = new UIWallPlacer(vm, World, this, new List<int>());
            CustomControl = new UIFloorPainter(vm, World, this, new List<int>());
            CustomControl = new UIWallPainter(vm, World, this, new List<int>());
            CustomControl = new UIGrassPaint(vm, World, this, new List<int>());
            CustomControl = new UIRoofer(vm, World, this, new List<int>());
            CustomControl = new UITerrainFlatten(vm, World, this, new List<int>());
            CustomControl = new UITerrainRaiser(vm, World, this, new List<int>());
        }

        private void UpdateCutaway(UpdateState state)
        {
            if (vm.Context.Blueprint != null)
            {
                World.State.DynamicCutaway = (WallsMode == 1);
                //first we need to cycle the rooms that are being cutaway. Keep this up even if we're in all-cut mode.
                var mouseTilePos = World.EstTileAtPosWithScroll(new Vector2(state.MouseState.X, state.MouseState.Y));
                var roomHover = vm.Context.GetRoomAt(LotTilePos.FromBigTile((short)(mouseTilePos.X), (short)(mouseTilePos.Y), World.State.Level));
                var outside = (vm.Context.RoomInfo[roomHover].Room.IsOutside);
                if (!outside && !CutRooms.Contains(roomHover))
                    CutRooms.Add(roomHover); //outside hover should not persist like with other rooms.
                while (CutRooms.Count > 3) CutRooms.Remove(CutRooms.ElementAt(0));

                if (LastWallMode != WallsMode)
                {
                    if (WallsMode == 0) //walls down
                    {
                        LastCuts = new bool[vm.Context.Architecture.Width * vm.Context.Architecture.Height];
                        vm.Context.Blueprint.Cutaway = LastCuts;
                        vm.Context.Blueprint.Changes.SetFlag(BlueprintGlobalChanges.WALL_CUT_CHANGED);
                        for (int i = 0; i < LastCuts.Length; i++) LastCuts[i] = true;
                    }
                    else if (WallsMode == 1)
                    {
                        MouseCutRect = new Rectangle();
                        LastCutRooms = new HashSet<uint>() { uint.MaxValue }; //must regenerate cuts
                    }
                    else //walls up or roof
                    {
                        LastCuts = new bool[vm.Context.Architecture.Width * vm.Context.Architecture.Height];
                        vm.Context.Blueprint.Cutaway = LastCuts;
                        vm.Context.Blueprint.Changes.SetFlag(BlueprintGlobalChanges.WALL_CUT_CHANGED);
                    }
                    LastWallMode = WallsMode;
                }

                if (WallsMode == 1)
                {
                    HashSet<uint> finalRooms;
                    int recut = 0;
                    if (FSOEnvironment.SoftwareKeyboard)
                    {
                        // SPEC-BETA2 (F3): touch has no hover cursor. Putting every room of the floor into the
                        // cut set drops every wall to a cutaway stub (room-map walls belong to their room), so
                        // the lot renders without solid walls from the first frame. Keep the full wall envelope;
                        // the walls-down/walls-up modes remain available through the wall-mode controls.
                        ScratchCutRooms.Clear();
                        finalRooms = ScratchCutRooms;
                    }
                    else
                    {
                        if (RMBScroll || !MouseIsOn) return;
                        finalRooms = new HashSet<uint>(CutRooms);
                        var newCut = new Rectangle((int)(mouseTilePos.X - 2.5), (int)(mouseTilePos.Y - 2.5), 5, 5);
                        newCut.X -= VMArchitectureTools.CutCheckDir[(int)World.State.CutRotation][0] * 2;
                        newCut.Y -= VMArchitectureTools.CutCheckDir[(int)World.State.CutRotation][1] * 2;
                        if (newCut != MouseCutRect)
                        {
                            MouseCutRect = newCut;
                            recut = 1;
                        }
                    }

                    bool roomsChanged = LastCutRooms == null || !finalRooms.SetEquals(LastCutRooms);
                    if (LastFloor != World.State.Level || LastRotation != World.State.CutRotation || roomsChanged)
                    {
                        LastCuts = VMArchitectureTools.GenerateRoomCut(vm.Context.Architecture, World.State.Level, World.State.CutRotation, finalRooms);
                        recut = 2;
                        LastFloor = World.State.Level;
                        LastRotation = World.State.CutRotation;
                        if (FSOEnvironment.SoftwareKeyboard)
                        {
                            if (LastCutRooms == null) LastCutRooms = new HashSet<uint>();
                            else LastCutRooms.Clear();
                            foreach (var id in finalRooms) LastCutRooms.Add(id);
                        }
                        else
                        {
                            LastCutRooms = finalRooms;
                        }
                    }

                    if (recut > 0)
                    {
                        var finalCut = new bool[LastCuts.Length];
                        Array.Copy(LastCuts, finalCut, LastCuts.Length);
                        var notableChange = VMArchitectureTools.ApplyCutRectangle(vm.Context.Architecture, World.State.Level, finalCut, MouseCutRect);
                        if (recut > 1 || notableChange || LastRectCutNotable)
                        {
                            vm.Context.Blueprint.Cutaway = finalCut;
                            vm.Context.Blueprint.Changes.SetFlag(BlueprintGlobalChanges.WALL_CUT_CHANGED);
                        }
                        LastRectCutNotable = notableChange;
                    }
                }
            }
        }
    }
}
