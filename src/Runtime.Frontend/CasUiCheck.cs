using System.Reflection;
using FSO.Client;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics.Utils;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Panels.CAS;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Opt-in DF-UI-07 verification (DAYFRAME_CAS_CHECK=1 on --character-creation):
// exercises the real TS1CASScreen, C1-C11 fixes, menu animations (0042), blueprint side strips (0043),
// diagonal transitions (0044), and redesigned Create-a-Family screens (0045), saving PNG captures for visual audit.
internal sealed class CasUiCheck
{
    public static bool Enabled => Environment.GetEnvironmentVariable("DAYFRAME_CAS_CHECK") == "1";

    private readonly Queue<string> captures = new();
    private string phase = "map-wait";
    private int frames;
    private int mapFrames;
    private int pass;
    private int fail;
    private bool capturedDiagIn;
    private bool capturedDiagFull;
    private ushort deleteTestFamilyId;
    private uint[] deleteTestGuids = [];
    private string[] deleteTestFiles = [];

    public bool Finished { get; private set; }
    public bool Passed => Finished && fail == 0;

    private void Check(string name, bool ok, string detail)
    {
        if (ok) pass++; else fail++;
        Console.WriteLine($"[cas-check] {(ok ? "PASS" : "FAIL")} {name}: {detail}");
    }

    public void Update()
    {
        if (Finished) return;
        frames++;

        var cur = GameFacade.Screens?.CurrentUIScreen;

        // Capture diagonal transition mid-sweep and fully covered while it runs!
        if (UITravelTransition.Active)
        {
            if (!capturedDiagIn && frames >= 1)
            {
                capturedDiagIn = true;
                captures.Enqueue("dfui07-trans-diagonal-in.png");
            }
            else if (capturedDiagIn && !capturedDiagFull && frames >= 10)
            {
                capturedDiagFull = true;
                captures.Enqueue("dfui07-trans-diagonal-full.png");
            }
        }

        if (cur is TS1GameScreen game)
        {
            UpdateGame(game);
        }
        else if (cur is TS1CASScreen cas)
        {
            UpdateCas(cas);
        }
    }

    private void UpdateGame(TS1GameScreen game)
    {
        switch (phase)
        {
            case "map-wait" when game.TS1NeighPanel != null && ++mapFrames >= 65:
                Check("0043.blueprint-bg", game.Bg is UIBlueprintBg && game.Bg.Visible && game.Bg.Reveal >= 1f,
                    $"bg={game.Bg?.GetType().Name}, visible={game.Bg?.Visible}, reveal={game.Bg?.Reveal}");
                captures.Enqueue("dfui07-map-strips.png");
                // Test 0046 UIHouseSelectPanel Dayframe card on a real lot
                game.TS1NeighPanel.SelectHouse(70);
                Next("houseselect-open");
                break;

            case "houseselect-open" when frames >= 25:
                var hs = game.TS1NeighPanel?.LastHS;
                Check("0046.houseselect-open", hs != null && hs.PanelAlpha >= 0.99f && hs.EnterLot != null && hs.EnterLot.Primary,
                    $"present={hs != null}, alpha={hs?.PanelAlpha:0.000}, primaryEnter={hs?.EnterLot?.Primary}");
                captures.Enqueue("dfui07-houseselect-dayframe.png");
                Next("houseselect-close-trigger");
                break;

            case "houseselect-close-trigger" when captures.Count == 0 && frames >= 2:
                game.TS1NeighPanel?.ResetZoom();
                Next("houseselect-close");
                break;

            case "houseselect-close" when frames >= 20:
                // Test 0046 UIMobileAlert Dayframe confirmation dialog
                UIMobileAlert? testAlert = null;
                testAlert = new UIMobileAlert(new FSO.Client.UI.Controls.UIAlertOptions
                {
                    Title = FSO.Client.GameContent.ContentStrings.LocalizeUI("Confirm Action", "Confirmar Ação"),
                    Message = FSO.Client.GameContent.ContentStrings.LocalizeUI(
                        "The help system can alert you to important events and show features you may not know. Would you like to enable it now?",
                        "O sistema de ajuda pode alertá-lo sobre eventos importantes e também mostrar alguns recursos que talvez você não conheça. Gostaria de ativar o sistema de ajuda agora?"),
                    Buttons = FSO.Client.UI.Controls.UIAlertButton.YesNo(
                        _ => testAlert?.Close(),
                        _ => testAlert?.Close())
                });
                FSO.Client.UI.Framework.UIScreen.GlobalShowDialog(testAlert, true);
                Next("alert-open");
                break;

            case "alert-open" when frames >= 38:
                var openAlert = game.GetChildren().OfType<UIMobileAlert>().FirstOrDefault();
                Check("0046.alert-open", openAlert != null && openAlert.InterpolatedAnimation >= 0.99f && openAlert.ButtonMap.Count == 2,
                    $"present={openAlert != null}, anim={openAlert?.InterpolatedAnimation:0.000}, buttons={openAlert?.ButtonMap.Count}");
                captures.Enqueue("dfui07-alert-dayframe.png");
                Next("alert-close-trigger");
                break;

            case "alert-close-trigger" when captures.Count == 0 && frames >= 2:
                game.GetChildren().OfType<UIMobileAlert>().FirstOrDefault()?.Close();
                Next("alert-close");
                break;

            case "alert-close" when frames >= 28:
                Check("0046.alert-closed", !game.GetChildren().OfType<UIMobileAlert>().Any(),
                    $"remaining={game.GetChildren().OfType<UIMobileAlert>().Count()}");
                // Test 0046 title-less UIMobileAlert (collapsed header, no orphan gold divider, generous button spacing)
                UIMobileAlert? noTitleAlert = null;
                noTitleAlert = new UIMobileAlert(new FSO.Client.UI.Controls.UIAlertOptions
                {
                    Title = "",
                    Message = "Abriu uma nova companhia de táxis na cidade! Chame-os por telefone para ir à Cidade. Seus Sims podem também ligar para os seus amigos e convidá-los para sair!",
                    Buttons = FSO.Client.UI.Controls.UIAlertButton.Ok(_ => noTitleAlert?.Close())
                });
                FSO.Client.UI.Framework.UIScreen.GlobalShowDialog(noTitleAlert, true);
                Next("notitle-alert-open");
                break;

            case "notitle-alert-open" when frames >= 38:
                var ntAlert = game.GetChildren().OfType<UIMobileAlert>().FirstOrDefault();
                Check("0046.notitle-alert-open", ntAlert != null && ntAlert.InterpolatedAnimation >= 0.99f && ntAlert.ScaleX == 1f,
                    $"present={ntAlert != null}, anim={ntAlert?.InterpolatedAnimation:0.000}, scale={ntAlert?.ScaleX:0.000}");
                captures.Enqueue("dfui07-alert-notitle.png");
                Next("notitle-alert-close-trigger");
                break;

            case "notitle-alert-close-trigger" when captures.Count == 0 && frames >= 2:
                game.GetChildren().OfType<UIMobileAlert>().FirstOrDefault()?.Close();
                Next("notitle-alert-close");
                break;

            case "notitle-alert-close" when frames >= 28:
                // Verify CAS button is hidden on Downtown (2), Vacation (3) and Studio Town (5), and visible on Main (4) and Magic Town (7)
                var sw = game.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault();
                bool casVisOk = false;
                if (sw != null)
                {
                    sw.PopMode(2); bool d2 = sw.CasBtn == null;
                    sw.PopMode(3); bool d3 = sw.CasBtn == null;
                    sw.PopMode(5); bool d5 = sw.CasBtn == null;
                    sw.PopMode(7); bool d7 = sw.CasBtn != null;
                    sw.PopMode(4); bool d4 = sw.CasBtn != null;
                    casVisOk = d2 && d3 && d5 && d7 && d4;
                }
                Check("0044.cas-btn-visibility", casVisOk, $"ok={casVisOk}");
                Next("chooser-open");
                break;

            case "chooser-open" when frames >= 2:
                // Test 0042 menu animation on UINeighbourhoodChooserDialog (crisp 1:1 opacity dissolve + vertical slide)
                game.ShowNeighbourhoodChooser();
                var chooser = game.GetChildren().OfType<UINeighbourhoodChooserDialog>().FirstOrDefault();
                Check("0042.chooser-open-start", chooser != null && chooser.ScaleX == 1f && chooser.Opacity < 0.5f && chooser.Y > 1f,
                    $"scale={chooser?.ScaleX:0.000}, opacity={chooser?.Opacity:0.000}, y={chooser?.Y:0.0}");
                Next("chooser-anim");
                break;

            case "chooser-anim" when frames >= 15:
                var chooserOpen = game.GetChildren().OfType<UINeighbourhoodChooserDialog>().FirstOrDefault();
                Check("0042.chooser-open-end", chooserOpen != null && chooserOpen.ScaleX == 1f && chooserOpen.Opacity >= 0.999f && chooserOpen.Y <= 0.1f,
                    $"scale={chooserOpen?.ScaleX:0.000}, opacity={chooserOpen?.Opacity:0.000}, y={chooserOpen?.Y:0.0}");
                captures.Enqueue("dfui07-chooser-open.png");
                Next("chooser-close-trigger");
                break;

            case "chooser-close-trigger" when frames >= 2:
                game.GetChildren().OfType<UINeighbourhoodChooserDialog>().FirstOrDefault()?.Close();
                Next("chooser-close");
                break;

            case "chooser-close" when frames >= 15:
                var chooserGone = !game.GetChildren().OfType<UINeighbourhoodChooserDialog>().Any();
                Check("0042.chooser-closed", chooserGone, $"removed={chooserGone}");

                // Test 0042 cheat menu & debug overlay animations
                game.CheatMenu.Open();
                Check("0042.cheat-open-start", game.CheatMenu.Visible && game.CheatMenu.ScaleX < 0.99f,
                    $"visible={game.CheatMenu.Visible}, scale={game.CheatMenu.ScaleX:0.000}");
                game.DebugOverlay.Toggle();
                Check("0042.debug-overlay-toggle", game.DebugOverlay.Mode == DebugOverlayMode.Compact && game.DebugOverlay.Visible,
                    $"mode={game.DebugOverlay.Mode}, visible={game.DebugOverlay.Visible}");
                Next("cheat-anim");
                break;

            case "cheat-anim" when frames >= 15:
                Check("0042.cheat-open-end", game.CheatMenu.Visible && game.CheatMenu.ScaleX >= 0.999f && game.CheatMenu.Opacity >= 0.999f,
                    $"scale={game.CheatMenu.ScaleX:0.000}, opacity={game.CheatMenu.Opacity:0.000}");
                Check("0042.debug-overlay-fade-in", game.DebugOverlay.Opacity >= 0.99f,
                    $"opacity={game.DebugOverlay.Opacity:0.000}");
                game.CheatMenu.Close();
                game.DebugOverlay.Toggle(); // Full
                game.DebugOverlay.Toggle(); // Off
                Next("enter-cas");
                break;

            case "enter-cas" when frames >= 15:
                Check("0042.cheat-closed", !game.CheatMenu.Visible, $"visible={game.CheatMenu.Visible}");
                Check("0042.debug-overlay-closed", !game.DebugOverlay.Visible && game.DebugOverlay.Mode == DebugOverlayMode.Off,
                    $"visible={game.DebugOverlay.Visible}, mode={game.DebugOverlay.Mode}");

                // Prepare UserData2 with a disposable unhoused family so C1 delete + FamilySelect list are exercised
                var provider = Content.Get().Neighborhood;
                provider.InitSpecific(1);
                var resident = provider.MainResource.List<FAMI>().First(x => x.FamilyGUIDs.Length > 0).FamilyGUIDs[0];
                var appearance = Content.Get().WorldObjects.Get(resident).Resource.Get<STR>(200)!;
                SimTemplateCreateInfo MakePerson(string name) => new("mafit", "lgt")
                {
                    Name = name,
                    Bio = "DF-UI-07 delete check",
                    BodyStringReplace = Enumerable.Range(0, appearance.Length).ToDictionary(x => x, x => appearance.GetString(x)),
                    PersonalityPoints = [500, 500, 500, 500, 500],
                    Child = appearance.GetString(0) == "child",
                    Gender = (short)(appearance.GetString(12) == "female" ? 1 : 0)
                };
                var fam = SimitoneNeighbourGenerator.CreateFamily("Temporaria", 2, [MakePerson("Um"), MakePerson("Dois")]);
                // Keep a second unhoused family so dfui07-cas-families-return.png visually proves family cards stay 100% opaque on return.
                SimitoneNeighbourGenerator.CreateFamily("Permanente", 2, [MakePerson("Ana"), MakePerson("Beto")]);
                deleteTestFamilyId = fam.ChunkID;
                deleteTestGuids = fam.FamilyGUIDs.ToArray();
                deleteTestFiles = deleteTestGuids
                    .Select(g => provider.GetNeighborIDForGUID(g))
                    .Where(id => id.HasValue)
                    .Select(id => provider.GetNeighborByID(id!.Value)?.Name)
                    .Where(name => !string.IsNullOrEmpty(name))
                    .Select(name => Path.Combine(provider.UserPath, "Characters", $"{name}.iff"))
                    .ToArray();

                // Verify C1 refuses deleting a housed family and system/townie families (#0, #2000+) without damaging Neighborhood.iff
                var housed = provider.MainResource.List<FAMI>().First(x => x.HouseNumber > 0 && x.FamilyGUIDs.Length > 0);
                bool housedRejected = !provider.DeleteFamily(housed.ChunkID);
                Check("C1.reject-housed-delete", housedRejected && provider.GetFamily(housed.ChunkID) != null,
                    $"rejected={housedRejected}, stillPresent={provider.GetFamily(housed.ChunkID) != null}");
                bool sys0Rejected = !provider.DeleteFamily(0);
                bool sys2000Rejected = !provider.DeleteFamily(2000);
                Check("C1.reject-system-families", sys0Rejected && sys2000Rejected && provider.GetFamily(0) != null,
                    $"id0Rejected={sys0Rejected}, id2000Rejected={sys2000Rejected}, id0Present={provider.GetFamily(0) != null}");

                // Enable transitions briefly to verify 0044 diagonal curtain entering CAS!
                UITravelTransition.Enabled = true;
                TS1CASScreen.NeighTypeFrom = 7; // verify C10 carries non-default mode
                UITravelTransition.RunDiagonal("df_trans_cas.png", () =>
                {
                    Simitone.Client.GameController.EnterCAS();
                }, 0.35f);
                Next("cas-wait-init");
                break;

            case "returned-from-cas" when !UITravelTransition.Active && frames >= 10:
                UITravelTransition.Enabled = false;
                Check("0044.return-to-map", game.TS1NeighPanel != null && !UITravelTransition.Active,
                    $"neighPanel={game.TS1NeighPanel != null}, transActive={UITravelTransition.Active}");
                Console.WriteLine($"[cas-check] SUMMARY: {pass} PASS, {fail} FAIL");
                Finished = true;
                break;
        }
    }

    private void UpdateCas(TS1CASScreen cas)
    {
        if (!cas.Initialized) return;
        if (UITravelTransition.Active) return;

        switch (phase)
        {
            case "cas-wait-init" when frames >= 45:
                UITravelTransition.Enabled = false;
                Check("0044.diagonal-captures", capturedDiagIn && capturedDiagFull,
                    $"in={capturedDiagIn}, full={capturedDiagFull}");
                Check("C10.neigh-type-from", TS1CASScreen.NeighTypeFrom == 7,
                    $"NeighTypeFrom={TS1CASScreen.NeighTypeFrom}");
                TS1CASScreen.NeighTypeFrom = 4;

                // C4: no "x" fallback body textures
                bool noX = cas.ActiveBodyTex != null && cas.ActiveBodyTex.Count > 0 && !cas.ActiveBodyTex.Contains("x")
                    && cas.ActiveBodies.Count == cas.ActiveBodyTex.Count && cas.ActiveHeads.Count > 0;
                Check("C4.no-x-body-tex", noX,
                    $"heads={cas.ActiveHeads?.Count}, bodies={cas.ActiveBodies?.Count}, hasX={cas.ActiveBodyTex?.Contains("x")}");

                // C11: PopulateReal synced *PositionLast
                Check("C11.carousel-pos-synced", cas.HeadPositionLast == (int)cas.HeadPosition && cas.BodyPositionLast == (int)cas.BodyPosition,
                    $"head={cas.HeadPosition:0.0}/{cas.HeadPositionLast}, body={cas.BodyPosition:0.0}/{cas.BodyPositionLast}");

                // C8: UITouchScroll ignores negative coord & FamilyCASItem uses FamilyList width
                var fl = cas.FamiliesPanel.FamilyList;
                int selBefore = cas.FamiliesPanel.Selection;
                fl.Select(new Microsoft.Xna.Framework.Point(0, -20));
                var firstItem = fl.GetChildren().OfType<UIFamilyCASItem>().FirstOrDefault();
                Check("C8.scroll-and-width", cas.FamiliesPanel.Selection == selBefore
                    && (firstItem == null || firstItem.MaxWidth == (int)fl.Size.X),
                    $"selAfterNeg={cas.FamiliesPanel.Selection} (was {selBefore}), itemMaxW={firstItem?.MaxWidth}, listW={fl.Size.X}");

                captures.Enqueue("dfui07-cas-families.png");
                Next("cas-delete-family");
                break;

            case "cas-delete-family" when frames >= 2:
                // C1: delete our disposable unhoused family through TryDeleteFamily and verify persistence reload
                bool listedBefore = cas.FamiliesPanel.Families.Any(f => f.ChunkID == deleteTestFamilyId);
                bool filesExistedBefore = deleteTestFiles.Length == 2 && deleteTestFiles.All(File.Exists);
                bool deleted = cas.TryDeleteFamily(deleteTestFamilyId);
                bool listedAfter = cas.FamiliesPanel.Families.Any(f => f.ChunkID == deleteTestFamilyId);
                bool filesGone = filesExistedBefore && deleteTestFiles.All(f => !File.Exists(f));
                var prov = Content.Get().Neighborhood;
                prov.InitSpecific(1);
                bool goneAfterReload = prov.GetFamily(deleteTestFamilyId) == null
                    && deleteTestGuids.All(g => prov.GetNeighborIDForGUID(g) == null);
                Check("C1.delete-family", listedBefore && deleted && !listedAfter && filesGone && goneAfterReload,
                    $"listedBefore={listedBefore}, existedBefore={filesExistedBefore}, deleted={deleted}, listedAfter={listedAfter}, filesGone={filesGone}, goneAfterReload={goneAfterReload}");

                // Enter FamilyEdit (Tela 2) via real mouse click on NewButton
                var onMouseNew = typeof(FSO.Client.UI.Controls.UIButton).GetMethod("OnMouseEvent", BindingFlags.Instance | BindingFlags.NonPublic)!;
                onMouseNew.Invoke(cas.FamiliesPanel.NewButton, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseDown, null]);
                onMouseNew.Invoke(cas.FamiliesPanel.NewButton, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseUp, null]);
                Next("cas-family-edit");
                break;

            case "cas-family-edit" when frames >= 40:
                // C9: AvatarOptions has 2 buttons (edit + delete), no dummy ID=0 button
                var catCount = cas.FamilyPanel.AvatarOptions.CatSwitchButtons.Count;
                Check("C9.avatar-options-no-dummy", catCount == 2, $"buttonCount={catCount}");

                // Capture FamilyEdit with typed surname text to verify vertical centering, Novo Sim medallion and bottom bar symmetry.
                cas.FamilyPanel.SecondName.CurrentText = "aaaaaaaaaaaaaaaaaaaaa";
                captures.Enqueue("dfui07-cas-family-edit.png");
                Next("cas-family-edit-checks");
                break;

            case "cas-family-edit-checks" when frames >= 2:
                cas.FamilyPanel.SecondName.CurrentText = "";
                // C5: verify CASToNeighGen hand slots 19..22 for adult
                var toGen = typeof(TS1CASScreen).GetMethod("CASToNeighGen", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var adultMember = new CASFamilyMember
                {
                    Name = "Teste", Bio = "", Gender = 0, SkinColor = "lgt",
                    Head = cas.ActiveHeads[0], HeadTex = cas.ActiveHeadTex[0],
                    Body = cas.ActiveBodies[0], BodyTex = cas.ActiveBodyTex[0], HandgroupTex = cas.ActiveHandgroupTex[0],
                    Personality = [500, 500, 500, 500, 500]
                };
                var info = (SimTemplateCreateInfo)toGen.Invoke(cas, [adultMember])!;
                bool handsOk = info.BodyStringReplace[19].Contains("HAND=huap", StringComparison.OrdinalIgnoreCase)
                    && info.BodyStringReplace[20].Contains("HAND=huap", StringComparison.OrdinalIgnoreCase)
                    && info.BodyStringReplace[21].StartsWith("HmLC,HAND=huac", StringComparison.OrdinalIgnoreCase)
                    && info.BodyStringReplace[22].StartsWith("HmRC,HAND=huac", StringComparison.OrdinalIgnoreCase);
                Check("C5.hand-slots-19-22", handsOk,
                    $"19={info.BodyStringReplace[19]}, 20={info.BodyStringReplace[20]}, 21={info.BodyStringReplace[21]}, 22={info.BodyStringReplace[22]}");

                // Enter SimEdit (Tela 3) via real mouse click on the "+ Novo Sim" button
                var avatarBtnsField = typeof(UIAvatarListPanel).GetField("Btns", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var avatarBtns = (System.Collections.IList)avatarBtnsField.GetValue(cas.FamilyPanel.AvatarList)!;
                var addSimBtn = (FSO.Client.UI.Controls.UIButton)avatarBtns[avatarBtns.Count - 1]!;
                var onMouseAdd = typeof(FSO.Client.UI.Controls.UIButton).GetMethod("OnMouseEvent", BindingFlags.Instance | BindingFlags.NonPublic)!;
                onMouseAdd.Invoke(addSimBtn, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseDown, null]);
                onMouseAdd.Invoke(addSimBtn, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseUp, null]);
                Next("cas-sim-tab0");
                break;

            case "cas-sim-tab0" when frames >= 45:
                // Check left category tab generous spacing requested by user
                var p = cas.CASPanel;
                float gap1 = p.PersonalityTabButton.Y - (p.SimTabButton.Y + 76f);
                float gap2 = p.BioTabButton.Y - (p.PersonalityTabButton.Y + 76f);
                Check("0045.left-tab-spacing", gap1 >= 18f && gap2 >= 18f && p.FirstNameTextBox.X >= 110f,
                    $"gap1={gap1:0}, gap2={gap2:0}, nameX={p.FirstNameTextBox.X:0}");

                // Verify real mouse-click dispatch works on UISimCASPanel buttons (regression guard for Opacity < 1f lockup)
                var onMouse = typeof(FSO.Client.UI.Controls.UIButton).GetMethod("OnMouseEvent", BindingFlags.Instance | BindingFlags.NonPublic)!;
                void RealClick(FSO.Client.UI.Controls.UIButton b)
                {
                    onMouse.Invoke(b, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseDown, null]);
                    onMouse.Invoke(b, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseUp, null]);
                }
                string beforeType = p.AType;
                RealClick(p.SimFemaleBtn);
                string afterFemale = p.AType;
                RealClick(p.PersonalityTabButton);
                int tabAfterPer = p.ActiveTab;
                RealClick(p.BioTabButton);
                int tabAfterBio = p.ActiveTab;
                RealClick(p.SimTabButton);
                int tabAfterSim = p.ActiveTab;
                RealClick(p.SimMaleBtn);
                Check("0045.cas-real-clicks", beforeType == "ma" && afterFemale == "fa" && tabAfterPer == 1 && tabAfterBio == 2 && tabAfterSim == 0 && p.AType == "ma",
                    $"type={beforeType}->{afterFemale}->{p.AType}, tabs={tabAfterPer}/{tabAfterBio}/{tabAfterSim}, op={p.SimFemaleBtn.Opacity:0.000}");

                // C2: whitespace-only first name keeps AcceptButton.Disabled == true
                p.FirstNameTextBox.CurrentText = "   ";
                Next("cas-sim-c2-check");
                break;

            case "cas-sim-c2-check" when frames >= 2:
                Check("C2.whitespace-name-disabled", cas.AcceptButton.Disabled, $"acceptDisabled={cas.AcceptButton.Disabled}");
                cas.CASPanel.FirstNameTextBox.CurrentText = "Clara";
                captures.Enqueue("dfui07-cas-sim-tab0.png");
                Next("cas-sim-goto-tab1");
                break;

            case "cas-sim-goto-tab1" when frames >= 2:
                // Switch to Personality tab (Tab 1)
                cas.CASPanel.SetTab(1);
                cas.CASPanel.Personalities[0].Points = 6;
                cas.CASPanel.Personalities[1].Points = 7;
                cas.CASPanel.Personalities[2].Points = 5;
                cas.CASPanel.Personalities[3].Points = 4;
                cas.CASPanel.Personalities[4].Points = 1;
                cas.CASPanel.UpdateTotalPoints();
                Next("cas-sim-tab1");
                break;

            case "cas-sim-tab1" when frames >= 4:
                captures.Enqueue("dfui07-cas-sim-tab1.png");
                Next("cas-sim-goto-tab2");
                break;

            case "cas-sim-goto-tab2" when frames >= 2:
                cas.CASPanel.SetTab(2);
                cas.CASPanel.BioEdit.CurrentText = "Gosta de arquitetura, musica e cafe.";
                Next("cas-sim-tab2");
                break;

            case "cas-sim-tab2" when frames >= 4:
                captures.Enqueue("dfui07-cas-sim-tab2.png");
                Next("cas-sim-finish");
                break;

            case "cas-sim-finish" when frames >= 2:
                // C7: PrepareEdit via ModifySim(false, -1) resets tab to 0!
                cas.ModifySim(false, -1);
                Check("C7.tab-reset-on-edit", cas.CASPanel.ActiveTab == 0, $"activeTab={cas.CASPanel.ActiveTab}");

                // C3: verify 8-Sim cap hides "+" button on UIAvatarListPanel
                var dummyList = new List<FSO.SimAntics.VMAvatar>();
                for (int i = 0; i < 8; i++) dummyList.Add(cas.BodyAvatars[i]);
                var capPanel = new UIAvatarListPanel(dummyList);
                var btnsField = typeof(UIAvatarListPanel).GetField("Btns", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var btnCountAt8 = ((System.Collections.ICollection)btnsField.GetValue(capPanel)!).Count;
                Check("C3.max-8-sims-cap", btnCountAt8 == 8, $"buttonsAt8Sims={btnCountAt8}");

                // Exit CAS back to neighbourhood (first pass through FamilyEdit -> FamilySelect to capture smooth opacity dissolve)
                cas.SetMode(UICASMode.FamilyEdit);
                Next("cas-mid-trans-wait");
                break;

            case "cas-mid-trans-wait" when frames >= 40:
                cas.SetMode(UICASMode.FamilySelect);
                Next("cas-mid-trans-capture");
                break;

            case "cas-mid-trans-capture" when frames >= 16:
                captures.Enqueue("dfui07-cas-family-trans.png");
                Next("cas-return-opacity");
                break;

            case "cas-return-opacity" when frames >= 35:
                var flRet = cas.FamiliesPanel.FamilyList;
                Check("0045.cas-return-opacity", flRet.Visible && flRet.Opacity >= 0.999f && flRet.BlendColor.A == 255,
                    $"visible={flRet.Visible}, opacity={flRet.Opacity:0.000}, blendA={flRet.BlendColor.A}");
                captures.Enqueue("dfui07-cas-families-return.png");
                Next("cas-exit");
                break;

            case "cas-exit" when captures.Count == 0 && frames >= 2:
                // Keep transitions enabled to verify the diagonal curtain reattaches across EnterGameMode and finishes cleanly!
                UITravelTransition.Enabled = true;
                cas.SetMode(UICASMode.ToNeighborhood);
                Next("returned-from-cas");
                break;
        }
    }

    private void Next(string next)
    {
        phase = next;
        frames = 0;
    }

    public void Draw(Action<string> capture)
    {
        while (captures.TryDequeue(out var name)) capture(name);
    }
}
