using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Client.UI.Model;
using FSO.Common.Rendering.Framework.Model;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Model.Commands;
using FSO.SimAntics.Utils;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Simitone.Client.UI.Screens;
using Simitone.Client.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Simitone.Client.UI.Panels
{
    public struct CheatExecResult
    {
        public bool Success;
        public string Message;
    }

    public class UICheatTextbox : UIContainer
    {
        private static readonly Dictionary<string, VMCheatContext.VMCheatType> cheatDefinitions = new Dictionary<string, VMCheatContext.VMCheatType>(StringComparer.OrdinalIgnoreCase)
        {
            { "moveobjects", VMCheatContext.VMCheatType.MoveObjects },
            { "move_objects", VMCheatContext.VMCheatType.MoveObjects },
            { "motherlode", VMCheatContext.VMCheatType.Budget },
            { "klapaucius", VMCheatContext.VMCheatType.Budget },
            { "rosebud", VMCheatContext.VMCheatType.Budget },
            { "giveMoney", VMCheatContext.VMCheatType.Budget },
            { "money", VMCheatContext.VMCheatType.Budget }
        };

        private UITextBox baseTextbox;
        private Texture2D baseTexture;
        private VM ts1VM;
        private TS1GameScreen gameScreen;
        public bool HandleShortcut { get; set; } = true;

        private readonly List<string> History = new List<string>();
        private int HistoryIndex = -1;

        /// <summary>
        /// An empty UICheatTextbox
        /// </summary>
        public UICheatTextbox(FSO.SimAntics.VM vm) : this(vm, "")
        {
        }

        public UICheatTextbox(TS1GameScreen game) : this(game?.vm, "")
        {
            gameScreen = game;
        }

        /// <summary>
        /// A UICheatTextbox with text
        /// </summary>
        public UICheatTextbox(FSO.SimAntics.VM vm, string initialText)
        {
            ts1VM = vm;
            baseTextbox = new UITextBox()
            {
                CurrentText = initialText,
                FlashOnEmpty = true,
                MaxLines = 1,
                ID = "UICheatTextboxBase",
            };
            // DF-UI-08 (0058): navy nine-slice with a gold ring (margins of 8), ivory text and an 8 px left inset.
            baseTexture = FSO.Content.Content.Get().CustomUI.Get("df_cheat_textbox.png").Get(GameFacade.GraphicsDevice);
            baseTextbox.SetBackgroundTexture(baseTexture, 8, 8, 8, 8);
            baseTextbox.TextStyle = baseTextbox.TextStyle.Clone();
            baseTextbox.TextStyle.Color = new Color(246, 240, 226);
            baseTextbox.TextMargin = new Rectangle(8, 2, 8, 3);
            Size = new Vector2(200, 23);
            baseTextbox.SetSize(200, 23);
            Add(baseTextbox);
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            if (HandleShortcut)
            {
                var pressedKeys = state.KeyboardState.GetPressedKeys();
                if ((pressedKeys.Contains(Keys.LeftControl) || pressedKeys.Contains(Keys.RightControl))
                    && (pressedKeys.Contains(Keys.LeftShift) || pressedKeys.Contains(Keys.RightShift))
                    && state.NewKeys.Contains(Keys.C))
                {
                    Visible = !Visible;
                }
            }
            baseTextbox.Visible = Visible;
            if (Visible)
            {
                if (state.NewKeys.Contains(Keys.Up) && History.Count > 0)
                {
                    if (HistoryIndex < 0) HistoryIndex = History.Count - 1;
                    else HistoryIndex = Math.Max(0, HistoryIndex - 1);
                    baseTextbox.CurrentText = History[HistoryIndex];
                }
                else if (state.NewKeys.Contains(Keys.Down) && History.Count > 0 && HistoryIndex >= 0)
                {
                    HistoryIndex++;
                    if (HistoryIndex >= History.Count)
                    {
                        HistoryIndex = -1;
                        baseTextbox.CurrentText = "";
                    }
                    else baseTextbox.CurrentText = History[HistoryIndex];
                }
                else if (state.NewKeys.Contains(Keys.Enter))
                {
                    var text = baseTextbox.CurrentText;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        History.Add(text);
                        HistoryIndex = -1;
                    }
                    var res = ExecuteCommand(gameScreen, ts1VM, text);
                    if (string.IsNullOrWhiteSpace(text) || res.Success) Visible = false;
                }
            }
        }

        public static CheatExecResult ExecuteCommand(TS1GameScreen game, VM vm, string rawInput)
        {
            string Loc(string en, string pt) => ContentStrings.LocalizeUI(en, pt);

            if (string.IsNullOrWhiteSpace(rawInput))
            {
                return new CheatExecResult { Success = false, Message = Loc("Enter a cheat command.", "Digite um comando de cheat.") };
            }

            if (vm == null)
            {
                FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Error);
                return new CheatExecResult { Success = false, Message = Loc("Cheats are only available inside a lot.", "Cheats só funcionam dentro de um lote.") };
            }

            var commandString = rawInput.Trim();
            var repetitions = GetRepetitions(commandString);
            var trimmedBase = TrimRepetitions(commandString).Trim();
            var parts = trimmedBase.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return new CheatExecResult { Success = false, Message = Loc("Invalid command.", "Comando inválido.") };
            }

            var cmd = parts[0].ToLowerInvariant();
            var arg1 = parts.Length > 1 ? parts[1].ToLowerInvariant() : null;

            // Client/VM utility cheats
            if (cmd == "help" || cmd == "ajuda")
            {
                return new CheatExecResult
                {
                    Success = true,
                    Message = Loc(
                        "Commands: rosebud, klapaucius, motherlode, giveMoney <n>, move_objects on|off, autonomy on|off, sim_speed 0..3, set_hour 0..23, max_motives",
                        "Comandos: rosebud, klapaucius, motherlode, giveMoney <n>, move_objects on|off, autonomy on|off, sim_speed 0..3, set_hour 0..23, max_motives")
                };
            }

            if (cmd == "autonomy" || cmd == "freewill")
            {
                bool target = arg1 == "on" || arg1 == "1" || arg1 == "true" || arg1 == "sim"
                    ? true
                    : (arg1 == "off" || arg1 == "0" || arg1 == "false" || arg1 == "nao" || arg1 == "não"
                        ? false
                        : !VM.FreeWill);
                VM.SetFreeWill(target, vm);
                GlobalSettings.Default.FreeWill = target;
                GlobalSettings.Default.Save();
                FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Click);
                var msg = target
                    ? Loc("Free Will enabled.", "Livre-arbítrio ativado.")
                    : Loc("Free Will disabled.", "Livre-arbítrio desativado.");
                DebugLogBuffer.Log(DebugLogLevel.Info, "[cheat] " + commandString + " -> " + msg);
                return new CheatExecResult { Success = true, Message = msg };
            }

            if (cmd == "sim_speed" || cmd == "speed")
            {
                if (!int.TryParse(arg1, out int spd) || spd < 0 || spd > 3)
                {
                    FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Error);
                    return new CheatExecResult { Success = false, Message = Loc("Usage: sim_speed <0|1|2|3>", "Uso: sim_speed <0|1|2|3>") };
                }
                if (game != null) game.ChangeSpeedTo(spd);
                else vm.SpeedMultiplier = spd == 0 ? 0 : (spd == 1 ? 1 : (spd == 2 ? 3 : 10));
                FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Click);
                var msg = spd == 0
                    ? Loc("Simulation paused.", "Simulação pausada.")
                    : string.Format(Loc("Simulation speed set to {0}x.", "Velocidade da simulação definida para {0}x."), spd);
                DebugLogBuffer.Log(DebugLogLevel.Info, "[cheat] " + commandString + " -> " + msg);
                return new CheatExecResult { Success = true, Message = msg };
            }

            if (cmd == "set_hour" || cmd == "hour")
            {
                if (!int.TryParse(arg1, out int hr) || hr < 0 || hr > 23)
                {
                    FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Error);
                    return new CheatExecResult { Success = false, Message = Loc("Usage: set_hour <0-23>", "Uso: set_hour <0-23>") };
                }
                var min = vm.Context.Clock.Minutes;
                if (game?.Driver != null)
                {
                    game.Driver.SendCommand(new VMNetSetTimeCmd { Hours = hr, Minutes = min });
                }
                else
                {
                    vm.SendCommand(new VMNetSetTimeCmd { Hours = hr, Minutes = min });
                }
                FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Click);
                var msg = string.Format(Loc("Clock set to {0:00}:{1:00}.", "Relógio ajustado para {0:00}:{1:00}."), hr, min);
                DebugLogBuffer.Log(DebugLogLevel.Info, "[cheat] " + commandString + " -> " + msg);
                return new CheatExecResult { Success = true, Message = msg };
            }

            if (cmd == "max_motives" || cmd == "motives" || cmd == "maxmotives")
            {
                var ava = game?.SelectedAvatar ?? vm.GetAvatarByPersist(vm.MyUID);
                if (ava == null)
                {
                    FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Error);
                    return new CheatExecResult { Success = false, Message = Loc("No active Sim selected.", "Nenhum Sim ativo selecionado.") };
                }
                VMMotive[] motives =
                {
                    VMMotive.Hunger, VMMotive.Comfort, VMMotive.Hygiene, VMMotive.Bladder,
                    VMMotive.Energy, VMMotive.Fun, VMMotive.Social, VMMotive.Room
                };
                foreach (var m in motives) ava.SetMotiveData(m, 100);
                FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.BuyPlace);
                var msg = string.Format(Loc("All motives filled for {0}.", "Todos os motivos preenchidos para {0}."), ava.Name);
                DebugLogBuffer.Log(DebugLogLevel.Info, "[cheat] " + commandString + " -> " + msg);
                return new CheatExecResult { Success = true, Message = msg };
            }

            if (cmd == "water_tool")
            {
                if (game?.Frontend?.MainPanel != null)
                {
                    game.Frontend.MainPanel.SetMode(UIMainPanelMode.BUILD);
                    if (!game.Frontend.MainPanel.PanelActive) game.Frontend.MainPanel.Open();
                    game.Frontend.MainPanel.Switcher_OnCategorySelect(1); // Outdoors (terrain/water)
                    FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Click);
                    var msg = Loc("Opened Build > Outdoors (Water & Terrain tools).", "Modo Construção > Exterior aberto (Água e Terreno).");
                    DebugLogBuffer.Log(DebugLogLevel.Info, "[cheat] water_tool -> " + msg);
                    return new CheatExecResult { Success = true, Message = msg };
                }
            }

            // Native VMCheatContext commands
            var cheat = new VMNetCheatCmd();
            var context = new VMCheatContext();
            string feedback = null;

            switch (cmd)
            {
                case "klapaucius":
                case "rosebud":
                    context.Amount = (int)VMCheatContext.BudgetCheatPresetAmount.KLAPAUCIUS;
                    context.CheatBehavior = VMCheatContext.VMCheatType.Budget;
                    context.Repetitions = (byte)Math.Min(255, repetitions);
                    int roseTotal = context.Amount * (context.Repetitions + 1);
                    feedback = string.Format(ContentStrings.Locale.NumberCulture, Loc("Added §{0:N0} to family funds.", "Adicionado §{0:N0} aos fundos da família."), roseTotal);
                    break;
                case "motherlode":
                    context.Amount = (int)VMCheatContext.BudgetCheatPresetAmount.MOTHERLODE;
                    context.CheatBehavior = VMCheatContext.VMCheatType.Budget;
                    context.Repetitions = (byte)Math.Min(255, repetitions);
                    int motherTotal = context.Amount * (context.Repetitions + 1);
                    feedback = string.Format(ContentStrings.Locale.NumberCulture, Loc("Added §{0:N0} to family funds.", "Adicionado §{0:N0} aos fundos da família."), motherTotal);
                    break;
                default:
                    context = ParseVMCommand(cmd, arg1, vm, out feedback);
                    if (context != null) context.Repetitions = (byte)Math.Min(255, repetitions);
                    break;
            }

            if (context == null || context.CheatBehavior == VMCheatContext.VMCheatType.InvalidCheat)
            {
                FSO.HIT.HITVM.Get().PlaySoundEvent(UISounds.Error);
                return new CheatExecResult
                {
                    Success = false,
                    Message = string.Format(Loc("Unknown cheat: \"{0}\". Type 'help' for commands.", "Cheat desconhecido: \"{0}\". Digite 'ajuda' para listar comandos."), commandString)
                };
            }

            cheat.Context = context;
            vm.SendCommand(cheat);

            var sndEvent = context.CheatBehavior == VMCheatContext.VMCheatType.Budget ? UISounds.BuyPlace : UISounds.Click;
            FSO.HIT.HITVM.Get().PlaySoundEvent(sndEvent);
            DebugLogBuffer.Log(DebugLogLevel.Info, "[cheat] " + commandString + " -> " + feedback);
            return new CheatExecResult { Success = true, Message = feedback };
        }

        private static string TrimRepetitions(string input)
        {
            return input.Replace(";", "").Replace("!", "");
        }

        private static int GetRepetitions(string input)
        {
            var repetitions = input.Count(x => x == '!');
            if (repetitions > 0 && repetitions <= input.Count(x => x == ';') + 1)
                return repetitions;
            return 0;
        }

        private static VMCheatContext ParseVMCommand(string cmd, string arg1, VM vm, out string feedback)
        {
            string Loc(string en, string pt) => ContentStrings.LocalizeUI(en, pt);
            feedback = null;

            if (!cheatDefinitions.TryGetValue(cmd, out var cheatType))
            {
                return null;
            }

            var context = new VMCheatContext { CheatBehavior = cheatType };

            if (cheatType == VMCheatContext.VMCheatType.MoveObjects)
            {
                bool target;
                if (arg1 == "on" || arg1 == "1" || arg1 == "true" || arg1 == "sim") target = true;
                else if (arg1 == "off" || arg1 == "0" || arg1 == "false" || arg1 == "nao" || arg1 == "não") target = false;
                else target = !vm.Context.Cheats.MoveObjects;

                context.Modifier = target;
                feedback = target
                    ? Loc("Move Objects enabled (move_objects on).", "Mover Objetos ativado (move_objects on).")
                    : Loc("Move Objects disabled (move_objects off).", "Mover Objetos desativado (move_objects off).");
                return context;
            }

            if (cheatType == VMCheatContext.VMCheatType.Budget)
            {
                if (!int.TryParse(arg1, out int amount) || amount == 0)
                {
                    return null;
                }
                context.Amount = amount;
                feedback = string.Format(ContentStrings.Locale.NumberCulture, Loc("Added §{0:N0} to family funds.", "Adicionado §{0:N0} aos fundos da família."), amount);
                return context;
            }

            return context;
        }
    }
}
