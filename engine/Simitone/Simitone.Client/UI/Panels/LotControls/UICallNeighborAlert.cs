using FSO.Client.UI.Framework;
using FSO.Content;
using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Panels.LotControls
{
    public class UICallNeighborAlert : UIMobileDialog
    {
        public UICallNeighborPanel NPanel;
        public short SelectedNeighbour
        {
            get
            {
                return NPanel.SelectedNeighbour;
            }
        }
        
        public event Action<int> OnResult;

        /// <summary>
        /// SPEC-BETA2 (F1): programmatic Cancel (Android Back) — same result path as the Cancel button,
        /// including the close animation and button disable handled by the panel.
        /// </summary>
        public void CancelFromBack()
        {
            NPanel?.CancelSelection();
        }

        public UICallNeighborAlert(short callerNID, VM vm)
        {
            Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Call Neighbour", "Ligar para Vizinho");
            var panelW = Math.Min(980, Math.Max(680, Width - 80));
            SetCardWidth(panelW + 56);
            var dialogH = Math.Min(490, Math.Max(360, ScrHeight - 48));
            SetHeight(dialogH);
            NPanel = new UICallNeighborPanel(callerNID, vm, panelW, dialogH - 108);
            NPanel.Position = new Microsoft.Xna.Framework.Vector2((Width - NPanel.PanelWidth) / 2, 82);
            NPanel.OnResult += (res) => { OnResult?.Invoke(res); Close(); };
            Add(NPanel);
        }
    }

    public class UICallNeighborPanel : UIContainer
    {
        public Dictionary<short, List<short>> NeighborsByFamilyID = new Dictionary<short, List<short>>();
        public UITouchStringList FamilyList;
        public UITouchStringList NeighbourList;
        public UIAvatarSelectButton Icon;
        public UIBigButton CallButton;
        public int SelectedFamily = -1;
        public short SelectedNeighbour = -1;
        public VM VM;

        public int PanelWidth { get; private set; }
        private int IconCenterX;

        public event Action<int> OnResult;

        /// <summary>
        /// SPEC-BETA2 (F1): programmatic Cancel (Android Back) — fires the same result as the Cancel button.
        /// </summary>
        public void CancelSelection()
        {
            OnResult?.Invoke(-1);
        }

        public UICallNeighborPanel(short callerNID, VM vm, int panelWidth = 1030, int listHeight = 350)
        {
            VM = vm;
            PanelWidth = panelWidth;
            var nb = Content.Get().Neighborhood;
            var neigh = nb.GetNeighborByID(callerNID);
            var rels = neigh.Relationships.Keys;
            //var rels = nb.Neighbors.NeighbourByID.Keys;

            foreach (var to in rels)
            {
                var tn = nb.GetNeighborByID((short)to);
                var family = tn.PersonData?.ElementAt((int)VMPersonDataVariable.TS1FamilyNumber) ?? 0;
                var gender = tn.PersonData?.ElementAt((int)VMPersonDataVariable.Gender) ?? 0; //can't call pets
                if (family != 0 && gender < 2)
                {
                    List<short> famList = null;
                    if (!NeighborsByFamilyID.TryGetValue(family, out famList))
                    {
                        famList = new List<short>();
                        NeighborsByFamilyID[family] = famList;
                    }

                    famList.Add((short)to);
                }
            }

            int btnW = panelWidth < 860 ? 200 : 275;
            int gap = panelWidth < 860 ? 20 : 50;
            int listW = Math.Max(180, (panelWidth - btnW - gap * 2) / 2);
            int rightColX = listW * 2 + gap * 2;
            IconCenterX = rightColX + btnW / 2;

            FamilyList = new UITouchStringList();
            FamilyList.Size = new Microsoft.Xna.Framework.Vector2(listW, listHeight);
            FamilyList.BackingList = NeighborsByFamilyID.Select(x => nb.GetFamilyString((ushort)x.Key).GetString(0)).ToList();
            FamilyList.Refresh();
            FamilyList.OnSelectionChange += FamilyList_OnSelectionChange;
            Add(FamilyList);

            NeighbourList = new UITouchStringList();
            NeighbourList.Size = new Microsoft.Xna.Framework.Vector2(listW, listHeight);
            NeighbourList.Position = new Microsoft.Xna.Framework.Vector2(listW + gap, 0);
            NeighbourList.OnSelectionChange += NeighbourList_OnSelectionChange;
            Add(NeighbourList);

            var cancelButton = new UIBigButton(false);
            cancelButton.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Cancel", "Cancelar");
            cancelButton.Position = new Microsoft.Xna.Framework.Vector2(rightColX, Math.Min(135, listHeight - 210));
            cancelButton.OnButtonClick += (btn) => { OnResult?.Invoke(-1); };
            cancelButton.Width = btnW;
            Add(cancelButton);

            CallButton = new UIBigButton(true);
            CallButton.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Call", "Ligar");
            CallButton.Position = new Microsoft.Xna.Framework.Vector2(rightColX, Math.Min(255, listHeight - 95));
            CallButton.OnButtonClick += (btn) => { OnResult?.Invoke(SelectedNeighbour); };
            CallButton.Width = btnW;
            Add(CallButton);

            NeighbourList_OnSelectionChange((NeighborsByFamilyID.Count==0)?-2:-1);

            OnResult += (res) => { CallButton.Disabled = true; cancelButton.Disabled = true; };
        }

        private void NeighbourList_OnSelectionChange(int obj)
        {
            if (Icon != null) { Remove(Icon); Icon = null; }
            if (obj == -1)
            {
                SelectedNeighbour = -1;
                CallButton.Disabled = true;
            } else
            {
                SelectedNeighbour = NeighborsByFamilyID.ElementAt(SelectedFamily).Value[obj];
                CallButton.Disabled = false;

                var guid = Content.Get().Neighborhood.GetNeighborByID(SelectedNeighbour).GUID;
                var temp = VM.Context.CreateObjectInstance(guid, LotTilePos.OUT_OF_WORLD, Direction.NORTH, true);
                Icon = new UIAvatarSelectButton(UIIconCache.GetObject(temp.BaseObject));
                Icon.BlueprintStyle = true;
                Icon.Position = new Microsoft.Xna.Framework.Vector2(IconCenterX, 60);
                Add(Icon);
                temp.Delete(VM.Context);
            }
        }

        private void FamilyList_OnSelectionChange(int obj)
        {
            var nb = Content.Get().Neighborhood;
            var unknown = FSO.Client.GameContent.ContentStrings.LocalizeUI("Unknown", "Desconhecido");
            //populate the rightmost list with the selected family
            NeighbourList.BackingList.Clear();
            if (obj != -1)
            {
                var people = NeighborsByFamilyID.ElementAt(obj).Value;
                NeighbourList.BackingList = 
                    people.Select(x => {
                        var guid = nb.GetNeighborByID(x).GUID;
                        var gobj = Content.Get().WorldObjects.Get(guid);
                        if (gobj == null) return unknown;
                        return gobj.Resource.Get<FSO.Files.Formats.IFF.Chunks.CTSS>(gobj.OBJ.CatalogStringsID)?.GetString(0) ?? unknown;
                        }
                    ).ToList();
            }
            NeighbourList.Refresh();
            NeighbourList_OnSelectionChange(-1);
            SelectedFamily = obj;
        }
    }
}
