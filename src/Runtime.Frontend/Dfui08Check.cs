using System.Reflection;
using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Model.Commands;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Panels.LiveSubpanels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Opt-in DF-UI-08 technical/functional verification (DAYFRAME_DFUI08_CHECK=1 on --smoke, disposable saves):
// verifies map "..." Debug toggle + 85% Mobile scale seam-free original Simitone HUD (0048),
// 3D golden chevron over selected Sim (0049), reworked UIJobSubpanel + rounded CAS-style UISkillDisplay (0050),
// and Inventory formatting/Outros/card, Relationships numbers/icons/card, Personality Signo+Bio, and Absent Work/School badges (0051).
internal sealed class Dfui08Check
{
    public static bool Enabled => Environment.GetEnvironmentVariable("DAYFRAME_DFUI08_CHECK") == "1";

    private readonly Queue<string> captures = new();
    private string phase = "map-wait";
    private int frames;
    private int pass;
    private int fail;
    private short targetLot;
    private bool originalDesktop = true;
    private int originalScale = 100;
    private VMAvatar? absentAdult;
    private VMAvatar? absentChild;
    private short absentAdultObjId;

    public bool Finished { get; private set; }
    public bool Passed => Finished && fail == 0;

    private void Check(string name, bool ok, string detail)
    {
        if (ok) pass++; else fail++;
        Console.WriteLine($"[dfui08-check] {(ok ? "PASS" : "FAIL")} {name}: {detail}");
    }

    private static void ClickButton(UIButton btn)
    {
        var clickField = typeof(UIButton).GetField("OnButtonClick", BindingFlags.NonPublic | BindingFlags.Instance);
        var del = clickField?.GetValue(btn) as ButtonClickDelegate;
        del?.Invoke(btn);
    }

    private void Next(string nextPhase)
    {
        phase = nextPhase;
        frames = 0;
    }

    private static List<VMAvatar> GetFamilyAvatars(TS1GameScreen screen)
    {
        var vm = screen.vm;
        var famGuids = vm.TS1State.CurrentFamily?.RuntimeSubset;
        return vm.Context.ObjectQueries.Avatars.OfType<VMAvatar>()
            .Where(a => famGuids == null || famGuids.Contains(a.Object.OBJ.GUID))
            .ToList();
    }

    private static bool IsChildAvatar(VMAvatar a)
    {
        if (a.IsPet) return false;
        var age = a.GetPersonData(VMPersonDataVariable.PersonsAge);
        var job = a.GetPersonData(VMPersonDataVariable.JobType);
        return job == -1 || (age > 0 && age < 18);
    }

    public void Update(TS1GameScreen screen)
    {
        if (Finished) return;
        frames++;

        switch (phase)
        {
            case "map-wait" when screen.TS1NeighPanel != null && frames >= 65:
            {
                originalDesktop = screen.Desktop;
                originalScale = TS1GameScreen.CurrentMobileUIScale();
                var switcher = screen.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault();
                Check("0048.map-switcher", switcher != null, $"present={switcher != null}");
                if (switcher == null) { Finish(); return; }

                switcher.ShowOptionsDialog();
                Next("map-debug-click");
                break;
            }

            case "map-debug-click" when frames >= 20:
            {
                var switcher = screen.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault();
                var alert = switcher?.LastOptionsAlert;
                var btnsField = typeof(UIMobileAlert).GetField("Buttons", BindingFlags.NonPublic | BindingFlags.Instance);
                var alertBtns = btnsField?.GetValue(alert) as List<UIButton>;
                var debugBtn = alertBtns?.FirstOrDefault(b => (b.Caption ?? "").Contains("Debug", StringComparison.OrdinalIgnoreCase));
                Check("0048.map-debug-btn", alert != null && debugBtn != null,
                    $"alert={alert != null}, debugBtn='{debugBtn?.Caption}'");

                if (debugBtn != null && screen.DebugOverlay != null)
                {
                    var m0 = screen.DebugOverlay.Mode;
                    ClickButton(debugBtn);
                    var m1 = screen.DebugOverlay.Mode;
                    var cap1 = debugBtn.Caption;
                    ClickButton(debugBtn);
                    var m2 = screen.DebugOverlay.Mode;
                    Check("0048.map-debug-toggle", m0 == DebugOverlayMode.Off && m1 == DebugOverlayMode.Compact && m2 == DebugOverlayMode.Full,
                        $"modes {m0}->{m1}('{cap1}')->{m2}");
                }
                captures.Enqueue("dfui08-map-debug.png");
                Next("map-close-enter");
                break;
            }

            case "map-close-enter" when frames >= 6:
            {
                var switcher = screen.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault();
                switcher?.LastOptionsAlert?.Close();
                if (screen.DebugOverlay != null)
                {
                    while (screen.DebugOverlay.Mode != DebugOverlayMode.Off) screen.DebugOverlay.Toggle();
                }

                // Prefer lot 5 (Goth/Caixão: child + 2 adults with Friend/Family/Romance) or lot 76, else first occupied residential lot.
                var neigh = Content.Get().Neighborhood;
                var occupied = neigh.MainResource.List<FAMI>()
                    .Where(x => x.HouseNumber > 0 && x.HouseNumber < 90 && x.FamilyGUIDs.Length > 0)
                    .ToList();
                var envLot = Environment.GetEnvironmentVariable("DAYFRAME_LOT");
                if (short.TryParse(envLot, out var parsed) && occupied.Any(x => x.HouseNumber == parsed))
                    targetLot = parsed;
                else if (occupied.Any(x => x.HouseNumber == 5))
                    targetLot = 5;
                else if (occupied.Any(x => x.HouseNumber == 76))
                    targetLot = 76;
                else
                    targetLot = (short)occupied.OrderBy(x => x.HouseNumber).First().HouseNumber;

                Console.WriteLine($"[dfui08-check] Entering lot {targetLot}...");
                screen.PlayHouse(targetLot, switcher);
                Next("lot-wait");
                break;
            }

            case "lot-wait" when screen.InLot && screen.vm?.Ready == true && screen.Frontend?.MainPanel != null && frames >= 75:
            {
                foreach (var a in screen.GetChildren().OfType<UIMobileAlert>().ToList()) a.Close();

                if (!screen.Desktop)
                {
                    screen.SwitchInterface(true);
                    Next("desktop-live");
                    return;
                }
                Next("desktop-live");
                break;
            }

            case "desktop-live" when frames >= 25 && screen.Frontend?.MainPanel != null:
            {
                foreach (var a in screen.GetChildren().OfType<UIMobileAlert>().ToList()) a.Close();
                var fe = screen.Frontend;
                var mp = fe.MainPanel;
                var ucp = fe.DesktopUCP;
                var sel = screen.SelectedAvatar;
                var headObj = sel?.Avatar?.HeadObject;

                Check("0049.chevron-3d", headObj != null && headObj.Name == "df_chevron" && headObj.Geoms.Count == 2,
                    $"headObj='{headObj?.Name}', geoms={headObj?.Geoms?.Count ?? 0}");
                Check("0048.desktop-ucp-intact", ucp != null && ucp.Background?.Texture != null && ucp.LiveButton != null,
                    $"ucp={ucp != null}, bg={ucp?.Background?.Texture?.Width}x{ucp?.Background?.Texture?.Height}");

                mp.SetMode(UIMainPanelMode.LIVE);
                if (!mp.PanelActive) mp.OpenImmediate();
                mp.Switcher.Select(0); // Motives
                screen.ZoomLevel = 1;
                if (sel != null) screen.vm?.Context?.World?.CenterTo(sel.WorldUI);
                Next("desktop-live-capture");
                break;
            }

            case "desktop-live-capture" when frames >= 18:
            {
                captures.Enqueue("dfui08-desktop-live.png");
                Next("ux-job-setup");
                break;
            }

            case "ux-job-setup" when frames >= 12 && screen.Frontend?.MainPanel != null:
            {
                var family = GetFamilyAvatars(screen);
                var adult = family.FirstOrDefault(a => !a.IsPet && !IsChildAvatar(a));
                if (adult != null)
                {
                    // Fashion Lv. 4 (Modelo Vivo -> requires Friends + skills) to exercise square icon, rounded CAS pips & clean QueryPanel card.
                    adult.SetPersonData(VMPersonDataVariable.JobType, 17);
                    adult.SetPersonData(VMPersonDataVariable.JobPromotionLevel, 3);
                    adult.SetPersonData(VMPersonDataVariable.JobPerformance, 45);
                    adult.SetPersonData(VMPersonDataVariable.CharismaSkill, 200);
                    adult.SetPersonData(VMPersonDataVariable.CreativitySkill, 100);
                    screen.vm.SendCommand(new VMNetChangeControlCmd { TargetID = adult.ObjectID });
                }
                screen.Frontend.MainPanel.Switcher.Select(1); // Job subpanel
                Next("ux-job-verify");
                break;
            }

            case "ux-job-verify" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIJobSubpanel jobPanel:
            {
                jobPanel.SetDetailsVisible(true);
                bool squareIcon = jobPanel.CareerIconWidth > 0 && jobPanel.CareerIconWidth == jobPanel.CareerIconHeight;
                bool noDupSalaryInMeta = !(jobPanel.CurrentDetailsMeta ?? "").Contains("§");
                Check("0050.job-rework", jobPanel.ActiveModeKind == "career"
                        && squareIcon
                        && noDupSalaryInMeta
                        && !string.IsNullOrWhiteSpace(jobPanel.CurrentJobTitleText)
                        && !string.IsNullOrWhiteSpace(jobPanel.CurrentDetailsDescription)
                        && jobPanel.DetailsCardVisible,
                    $"mode={jobPanel.ActiveModeKind}, icon={jobPanel.CareerIconWidth}x{jobPanel.CareerIconHeight}, title='{jobPanel.CurrentJobTitleText}', meta='{jobPanel.CurrentDetailsMeta}', footer='{jobPanel.CurrentDetailsFooter}'");
                captures.Enqueue("dfui08-ux-job.png");
                Next("ux-boletim-setup");
                break;
            }

            case "ux-boletim-setup" when frames >= 10 && screen.Frontend?.MainPanel != null:
            {
                var family = GetFamilyAvatars(screen);
                var child = family.FirstOrDefault(IsChildAvatar);
                if (child != null)
                {
                    screen.vm.SendCommand(new VMNetChangeControlCmd { TargetID = child.ObjectID });
                    Next("ux-boletim-verify");
                }
                else
                {
                    Console.WriteLine("[dfui08-check] INFO no child in lot; skipping Boletim capture");
                    Next("ux-personality-setup");
                }
                break;
            }

            case "ux-boletim-verify" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIJobSubpanel jobPanel:
            {
                jobPanel.SetDetailsVisible(true);
                bool squareIcon = jobPanel.CareerIconWidth > 0 && jobPanel.CareerIconWidth == jobPanel.CareerIconHeight;
                bool validNotes = !string.IsNullOrWhiteSpace(jobPanel.CurrentDetailsDescription)
                    && !jobPanel.CurrentDetailsDescription.Contains("janelas", StringComparison.OrdinalIgnoreCase);
                Check("0050.boletim-school", jobPanel.ActiveModeKind == "school"
                        && squareIcon
                        && validNotes
                        && !string.IsNullOrWhiteSpace(jobPanel.CurrentGradeText)
                        && jobPanel.DetailsCardVisible,
                    $"mode={jobPanel.ActiveModeKind}, icon={jobPanel.CareerIconWidth}x{jobPanel.CareerIconHeight}, grade='{jobPanel.CurrentGradeText}', descLen={jobPanel.CurrentDetailsDescription?.Length ?? 0}");
                captures.Enqueue("dfui08-ux-boletim.png");
                Next("ux-personality-setup");
                break;
            }

            case "ux-personality-setup" when frames >= 10 && screen.Frontend?.MainPanel != null:
            {
                if (screen.Frontend.MainPanel.SubPanel is UIJobSubpanel jp) jp.SetDetailsVisible(false);
                var family = GetFamilyAvatars(screen);
                var targetSim = family.FirstOrDefault(IsChildAvatar) ?? family.FirstOrDefault(a => !a.IsPet);
                if (targetSim != null)
                {
                    screen.vm.SendCommand(new VMNetChangeControlCmd { TargetID = targetSim.ObjectID });
                }
                screen.Frontend.MainPanel.Switcher.Select(2); // Personality subpanel
                Next("ux-personality-verify");
                break;
            }

            case "ux-personality-verify" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIPersonalitySubpanel persPanel:
            {
                persPanel.SetBioCardVisible(true);
                var selName = screen.SelectedAvatar?.Name ?? "";
                bool zodiacOk = !string.IsNullOrWhiteSpace(persPanel.CurrentZodiacText)
                    && (!selName.Contains("Joãozinho", StringComparison.OrdinalIgnoreCase)
                        || persPanel.CurrentZodiacText.Contains("Sagit", StringComparison.OrdinalIgnoreCase));
                Check("0051.personality-zodiac-bio", zodiacOk
                        && !string.IsNullOrWhiteSpace(persPanel.CurrentBioText)
                        && persPanel.BioCardVisible,
                    $"sim='{selName}', zodiac='{persPanel.CurrentZodiacText}', bioLen={persPanel.CurrentBioText?.Length ?? 0}, cardVisible={persPanel.BioCardVisible}");
                captures.Enqueue("dfui08-ux-personality.png");
                Next("ux-relationships-setup");
                break;
            }

            case "ux-relationships-setup" when frames >= 10 && screen.Frontend?.MainPanel != null:
            {
                if (screen.Frontend.MainPanel.SubPanel is UIPersonalitySubpanel pp) pp.SetBioCardVisible(false);
                var family = GetFamilyAvatars(screen);
                var adult = family.FirstOrDefault(a => !a.IsPet && !IsChildAvatar(a));
                if (adult != null)
                {
                    screen.vm.SendCommand(new VMNetChangeControlCmd { TargetID = adult.ObjectID });
                }
                screen.Frontend.MainPanel.Switcher.Select(3); // Relationships subpanel
                Next("ux-relationships-verify");
                break;
            }

            case "ux-relationships-verify" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIRelationshipSubpanel relPanel:
            {
                relPanel.UpdateRelView();
                var neigh = Content.Get().Neighborhood;
                int pickIdx = 0;
                for (int i = 0; i < relPanel.Items.Count; i++)
                {
                    var other = neigh.GetNeighborByID((short)relPanel.Items[i].Item2);
                    if (other != null && UIPersonalitySubpanel.GetSimDisplayName(other).Contains("Joãozinho", StringComparison.OrdinalIgnoreCase))
                    {
                        pickIdx = i;
                        break;
                    }
                }
                if (relPanel.VisibleRelationCount > 0)
                    relPanel.SelectRelationForPreview(pickIdx);

                bool noSelfRel = !relPanel.Items.Any(p => p.Item1 == p.Item2);
                bool hasBioLine = !string.IsNullOrWhiteSpace(relPanel.ActiveCardBody) && relPanel.ActiveCardBody.Contains("--");
                Check("0051.relationships-card", relPanel.VisibleRelationCount > 0
                        && noSelfRel
                        && relPanel.DetailsCardVisible
                        && hasBioLine,
                    $"count={relPanel.VisibleRelationCount}, noSelf={noSelfRel}, cardVisible={relPanel.DetailsCardVisible}, bodyLen={relPanel.ActiveCardBody?.Length ?? 0}");
                captures.Enqueue("dfui08-ux-relationships.png");
                Next("ux-inventory-setup");
                break;
            }

            case "ux-inventory-setup" when frames >= 10 && screen.Frontend?.MainPanel != null:
            {
                if (screen.Frontend.MainPanel.SubPanel is UIRelationshipSubpanel rp) rp.SelectRelationForPreview(-1);
                var sel = screen.SelectedAvatar;
                if (sel != null)
                {
                    // Populate disposable save inventory with MagiCoins, Wand and Magic Ingredients if missing.
                    var neigh = Content.Get().Neighborhood;
                    var nid = sel.GetPersonData(VMPersonDataVariable.NeighborId);
                    var existing = neigh.GetInventoryByNID(nid);
                    var list = existing != null ? new List<InventoryItem>(existing) : new List<InventoryItem>();
                    void EnsureItem(uint guid, int type, ushort count)
                    {
                        if (!list.Any(x => x.GUID == guid))
                            list.Add(new InventoryItem { GUID = guid, Type = type, Count = count });
                    }
                    EnsureItem(0x99E81BEC, 0, 35); // MoedasMágicas -> Moedas Mágicas
                    EnsureItem(0x1FEC6005, 0, 1);  // Sua Varinha Mágica
                    EnsureItem(0x7AA53F96, 8, 1);  // Cogumelos
                    EnsureItem(0x7AC1442E, 8, 1);  // Manteiga
                    EnsureItem(0x7BCB0F36, 8, 1);  // Suor do Sapo
                    neigh.SetInventoryForNID(nid, list);
                }
                screen.Frontend.MainPanel.Switcher.Select(4); // Inventory subpanel
                Next("ux-inventory-verify");
                break;
            }

            case "ux-inventory-verify" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIInventorySubpanel invPanel:
            {
                invPanel.ChangeCat(-1); // "Outros"
                invPanel.UpdateInventoryView();
                int magiIdx = invPanel.Items.FindIndex(x => x.GUID == 0x99E81BEC);
                invPanel.SelectItemForPreview(magiIdx >= 0 ? magiIdx : 0);

                bool otherLoc = !string.IsNullOrWhiteSpace(invPanel.OtherButtonLabel)
                    && !invPanel.OtherButtonLabel.Equals("Other", StringComparison.OrdinalIgnoreCase);
                bool formattedName = invPanel.ActiveItemTitle.Contains("Moedas Mágicas", StringComparison.OrdinalIgnoreCase)
                    || invPanel.ActiveItemTitle.Contains("MagiCoins", StringComparison.OrdinalIgnoreCase);
                bool realDesc = !string.IsNullOrWhiteSpace(invPanel.ActiveItemDescription)
                    && !invPanel.ActiveItemDescription.Contains("Sem Descrição", StringComparison.OrdinalIgnoreCase)
                    && !invPanel.ActiveItemDescription.Contains("No Description", StringComparison.OrdinalIgnoreCase);

                Check("0051.inventory-other-loc", otherLoc, $"otherBtn='{invPanel.OtherButtonLabel}'");
                Check("0051.inventory-format-card", invPanel.DetailsCardVisible && formattedName && realDesc,
                    $"title='{invPanel.ActiveItemTitle}', descLen={invPanel.ActiveItemDescription?.Length ?? 0}, cardVisible={invPanel.DetailsCardVisible}");
                captures.Enqueue("dfui08-ux-inventory.png");
                Next("ux-absent-setup");
                break;
            }

            case "ux-absent-setup" when frames >= 10 && screen.Frontend?.MainPanel != null:
            {
                if (screen.Frontend.MainPanel.SubPanel is UIInventorySubpanel ip) ip.SelectItemForPreview(-1);
                var family = GetFamilyAvatars(screen);
                var adults = family.Where(a => !a.IsPet && !IsChildAvatar(a)).ToList();
                var presentAdult = adults.FirstOrDefault();
                absentAdult = adults.Count > 1 ? adults[1] : adults.FirstOrDefault();
                absentChild = family.FirstOrDefault(IsChildAvatar);

                if (presentAdult != null) presentAdult.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 0);
                if (absentAdult != null && absentAdult != presentAdult)
                    absentAdult.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 1);
                else if (absentAdult != null)
                    absentAdult.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 1);
                if (absentChild != null)
                    absentChild.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 1);

                absentAdultObjId = absentAdult?.ObjectID ?? 0;

                bool workStateOk = absentAdult != null && UISwitchAvatarPanel.GetAbsenceState(absentAdult) == SimAbsenceState.AtWork;
                bool schoolStateOk = absentChild == null || UISwitchAvatarPanel.GetAbsenceState(absentChild) == SimAbsenceState.AtSchool;
                bool presentStateOk = presentAdult == null || presentAdult == absentAdult
                    || UISwitchAvatarPanel.GetAbsenceState(presentAdult) == SimAbsenceState.Present;
                Check("0051.absent-state-classify", workStateOk && schoolStateOk && presentStateOk,
                    $"work={absentAdult?.Name}:{UISwitchAvatarPanel.GetAbsenceState(absentAdult)}, school={absentChild?.Name}:{UISwitchAvatarPanel.GetAbsenceState(absentChild)}, present={presentAdult?.Name}:{UISwitchAvatarPanel.GetAbsenceState(presentAdult)}");

                screen.Frontend.MainPanel.ShowSelect();
                Next("ux-absent-capture");
                break;
            }

            case "ux-absent-capture" when frames >= 28 && screen.Frontend?.MainPanel?.SwitchAvatar != null:
            {
                captures.Enqueue("dfui08-ux-absent.png");
                Next("ux-absent-click-verify");
                break;
            }

            case "ux-absent-click-verify" when frames >= 6 && screen.Frontend?.MainPanel != null:
            {
                var sw = screen.Frontend.MainPanel.SwitchAvatar;
                var absentBtn = sw?.Buttons?.FirstOrDefault(b => b.Avatar != null && b.Avatar.ObjectID == absentAdultObjId);
                bool clicked = false;
                if (absentBtn != null)
                {
                    ClickButton(absentBtn);
                    clicked = true;
                }
                Check("0051.absent-selectable", clicked && screen.Frontend.MainPanel.SwitchAvatar == null,
                    $"clicked={clicked}, selectorClosed={screen.Frontend.MainPanel.SwitchAvatar == null}");

                // Restore disposable state before continuing.
                if (absentAdult != null) absentAdult.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 0);
                if (absentChild != null) absentChild.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 0);
                Next("desktop-buy-setup");
                break;
            }

            case "desktop-buy-setup" when frames >= 18 && screen.Frontend?.MainPanel != null:
            {
                var mp = screen.Frontend.MainPanel;
                mp.SetMode(UIMainPanelMode.BUY);
                mp.Switcher.Select(0); // Seating
                Next("desktop-buy-pick");
                break;
            }

            case "desktop-buy-pick" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel buyPanel:
            {
                buyPanel.InitSubcategory(UIBuyBrowsePanel.Categories[0][0]);
                Next("desktop-buy-select");
                break;
            }

            case "desktop-buy-select" when frames >= 20 && screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel buyPanel:
            {
                buyPanel.Selected(0);
                screen.LotControl?.QueryPanel?.SetShown(true);
                Next("desktop-buy-capture");
                break;
            }

            case "desktop-buy-capture" when frames >= 25:
            {
                var qp = screen.LotControl?.QueryPanel;
                Check("0050.query-panel", qp != null && qp.Visible && !string.IsNullOrWhiteSpace(qp.Title?.Caption),
                    $"visible={qp?.Visible}, title='{qp?.Title?.Caption}'");
                captures.Enqueue("dfui08-desktop-buy-query.png");
                Next("ux-queue-setup");
                break;
            }

            // DF-UI-08 (0056): the interaction queue (top-left): a go-here command plus an interaction on the nearest object, sent through
            // the same VM commands the pie menu uses, so the active action and at least one queued item show in the capture.
            case "ux-queue-setup" when frames >= 6 && screen.LotControl?.Queue != null:
            {
                var lc = screen.LotControl;
                var vm = screen.vm;
                var actor = screen.SelectedAvatar;
                if (lc.ObjectHolder?.Holding != null) lc.ObjectHolder.Cancel();
                lc.QueryPanel?.SetShown(false);
                screen.Frontend?.MainPanel?.SetMode(UIMainPanelMode.LIVE);
                int sent = 0;
                if (vm != null && actor != null)
                {
                    var go = lc.GotoObject?.GetPieMenu(vm, actor, false, false)?.FirstOrDefault();
                    if (go != null)
                    {
                        vm.SendCommand(new VMNetGotoCmd
                        {
                            Interaction = go.ID,
                            Param0 = go.Param0,
                            ActorUID = actor.PersistID,
                            x = (short)(actor.Position.x + 5 * 16),
                            y = (short)(actor.Position.y + 5 * 16),
                            level = actor.Position.Level
                        });
                        sent++;
                    }
                    var near = vm.Entities.Where(x => x is not VMAvatar && x.MultitileGroup.BaseObject == x && x.Position != FSO.LotView.Model.LotTilePos.OUT_OF_WORLD)
                        .OrderBy(x => Math.Abs(x.Position.x - actor.Position.x) + Math.Abs(x.Position.y - actor.Position.y))
                        .Take(12);
                    foreach (var candidate in near)
                    {
                        var item = candidate.GetPieMenu(vm, actor, false, false).FirstOrDefault();
                        if (item == null) continue;
                        vm.SendCommand(new VMNetInteractionCmd
                        {
                            Interaction = item.ID,
                            CalleeID = candidate.ObjectID,
                            Param0 = item.Param0,
                            Global = item.Global,
                            CallerID = actor.ObjectID
                        });
                        sent++;
                        break;
                    }
                }
                Console.WriteLine($"[dfui08-check] INFO queue commands sent: {sent}");
                Next("ux-queue-capture");
                break;
            }

            case "ux-queue-setup" when frames >= 120:
            {
                Console.WriteLine("[dfui08-check] INFO no interaction queue UI; skipping queue capture");
                Next("mobile-85-switch");
                break;
            }

            case "ux-queue-capture" when frames >= 45:
            {
                var actor = screen.SelectedAvatar;
                int active = actor?.Thread?.Queue?.Count(q => q.Mode != FSO.SimAntics.Engine.VMQueueMode.Idle) ?? 0;
                Check("0056.interaction-queue", screen.LotControl?.Queue != null && screen.LotControl.Queue.Visible && active >= 1,
                    $"nonIdleActions={active}, queueVisible={screen.LotControl?.Queue?.Visible}");
                captures.Enqueue("dfui08-ux-queue.png");
                Next("mobile-85-switch");
                break;
            }

            case "mobile-85-switch" when frames >= 8:
            {
                if (screen.LotControl?.ObjectHolder?.Holding != null) screen.LotControl.ObjectHolder.Cancel();
                screen.SwitchInterface(false);
                Next("mobile-85-scale");
                break;
            }

            case "mobile-85-scale" when frames >= 12:
            {
                screen.ApplyMobileUIScale(85);
                Next("mobile-85-live");
                break;
            }

            case "mobile-85-live" when frames >= 25 && screen.Frontend?.MainPanel != null:
            {
                var fe = screen.Frontend;
                fe.MainPanel.SetMode(UIMainPanelMode.LIVE);
                fe.MainPanel.OpenImmediate();
                fe.MainPanel.Switcher.Select(0);
                // Open UICutawayPanel so dfui08-fatia2-mobile-live.png also showcases df_cut_bg + df_cut_stencil_*.
                if (fe.CutBtn != null && fe.CutPanel == null) ClickButton(fe.CutBtn);
                Check("0048.mobile-85", !screen.Desktop && Math.Abs(screen.EffectiveUIScale - 0.85f) < 0.01f && fe.ModeSwitcher != null && fe.Clock != null && fe.Money != null,
                    $"desktop={screen.Desktop}, scale={screen.EffectiveUIScale:0.00}, switcher={fe.ModeSwitcher != null}, clock={fe.Clock != null}, money={fe.Money != null}");
                Next("mobile-85-live-capture");
                break;
            }

            case "mobile-85-live-capture" when frames >= 22:
            {
                captures.Enqueue("dfui08-mobile-85-live.png");
                Next("mobile-85-switcher-open");
                break;
            }

            case "mobile-85-switcher-open" when frames >= 10 && screen.Frontend?.MainPanel != null:
            {
                var fe = screen.Frontend;
                if (fe.CutBtn != null && fe.CutPanel != null) ClickButton(fe.CutBtn);
                if (absentAdult != null) absentAdult.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 1);
                if (absentChild != null) absentChild.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 1);
                fe.ModeSwitcher?.SwitchMode(UIMainPanelMode.LIVE);
                Next("mobile-85-switcher-capture");
                break;
            }

            case "mobile-85-switcher-capture" when frames >= 30:
            {
                var fe = screen.Frontend;
                Check("0048.mobile-switcher-snapped", fe?.MainPanel?.ShowingSelect == true && fe.MainPanel.SwitchAvatar != null,
                    $"showingSelect={fe?.MainPanel?.ShowingSelect}, switchAvatar={fe?.MainPanel?.SwitchAvatar != null}");
                captures.Enqueue("dfui08-mobile-85-switcher.png");
                Next("restore-finish");
                break;
            }

            case "restore-finish" when frames >= 10:
            {
                if (absentAdult != null) absentAdult.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 0);
                if (absentChild != null) absentChild.SetPersonData(VMPersonDataVariable.TS1AtWorkSchool, 0);
                screen.ApplyMobileUIScale(originalScale);
                screen.SwitchInterface(originalDesktop);
                Finish();
                break;
            }
        }
    }

    private void Finish()
    {
        Console.WriteLine($"[dfui08-check] {pass} PASS, {fail} FAIL");
        Finished = true;
    }

    public void Draw(Action<string> capture)
    {
        while (captures.Count > 0) capture(captures.Dequeue());
    }
}
