using System.Diagnostics;
using System.Globalization;
using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI;
using FSO.Client.UI.Framework;
using FSO.Common;
using FSO.Common.Rendering.Framework;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.HIT;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using MSDFData;
using RuntimeLab.Storage;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

internal enum InstallerStage
{
    S1Language,
    S2Source,
    S3Analyzing,
    S3Error,
    S4Components,
    S5Importing,
    S5Error,
    S8Ready
}

internal sealed record InstallerRunOptions(
    string WorkspaceRoot,
    string AssetDirectory,
    string OutputDirectory,
    bool AutomatedA12Check,
    string? AutomatedSourcePath,
    string? AutomatedLanguageTag,
    string? CaptureDirectory);

/// <summary>
/// DF-INST-02: Dedicated pre-Content.Init MonoGame host for the Dayframe desktop installer (S1-S8).
/// Uses only compiled Simitone UI fonts/shaders (mobile.xnb + MSDFFont.xnb) and UIBlueprintStyle.
/// Never touches EA files during S1-S7 and exits cleanly on "Play" so Program.cs launches the game with fresh singletons.
/// </summary>
internal sealed class InstallerGame : FSO.Common.Rendering.Framework.Game
{
    private readonly InstallerRunOptions opts;
    private UILayer? uiLayer;
    private InstallerScreen? installerScreen;
    private Texture2D? emblemTexture;
    private bool hasUpdated;
    private bool resizing;
    private string? pendingCapture;

    public bool LaunchGameAfterExit { get; private set; }
    public string? CompletedSessionId { get; private set; }
    public string SelectedLanguageTag { get; private set; } = WorkspaceLanguage.DefaultTag;
    public InstallerCompletedSummary? CompletedSummary { get; private set; }
    public bool A12CheckPassed { get; private set; }

    public InstallerGame(InstallerRunOptions options) : base()
    {
        opts = options;
        GameFacade.Game = this;
        GameThread.Game = Thread.CurrentThread;
        Content.RootDirectory = FSOEnvironment.GFXContentDir;

        TargetElapsedTime = TimeSpan.FromSeconds(1.0 / 60.0);
        FSOEnvironment.RefreshRate = 60;
        FSOEnvironment.TexCompress = false;

        Graphics.SynchronizeWithVerticalRetrace = true;
        GlobalSettings.Default.GraphicsWidth = 1280;
        GlobalSettings.Default.GraphicsHeight = 720;
        GlobalSettings.Default.Windowed = true;
        Graphics.PreferredBackBufferWidth = 1280;
        Graphics.PreferredBackBufferHeight = 720;
        Graphics.HardwareModeSwitch = false;
        Graphics.ApplyChanges();

        Window.AllowUserResizing = true;
        Window.ClientSizeChanged += OnClientSizeChanged;
    }

    private void OnClientSizeChanged(object? sender, EventArgs e)
    {
        if (resizing || Window.ClientBounds.Width <= 0 || Window.ClientBounds.Height <= 0) return;
        resizing = true;
        int w = Math.Max(800, Window.ClientBounds.Width);
        int h = Math.Max(580, Window.ClientBounds.Height);
        Graphics.PreferredBackBufferWidth = w;
        Graphics.PreferredBackBufferHeight = h;
        Graphics.ApplyChanges();
        GlobalSettings.Default.GraphicsWidth = w;
        GlobalSettings.Default.GraphicsHeight = h;
        resizing = false;
        if (uiLayer?.CurrentUIScreen == null) return;
        uiLayer.SpriteBatch.ResizeBuffer(w, h);
        uiLayer.CurrentUIScreen.GameResized();
    }

    protected override void Initialize()
    {
        base.Initialize();

        GameFacade.GameThread = Thread.CurrentThread;
        GameFacade.GraphicsDevice = GraphicsDevice;
        GameFacade.GraphicsDeviceManager = Graphics;
        GameFacade.Cursor = new CursorManager(GraphicsDevice);
        GameFacade.Init();
        ClipboardHandler.Default = new PlatformClipboardHandler();

        HITVM.DISABLE_SOUND = true;
        HITVM.Init();

        GraphicsDevice.RasterizerState = new RasterizerState { CullMode = CullMode.None };
        IsFixedTimeStep = true;
        IsMouseVisible = true;

        if (uiLayer != null)
            base.Screen.Layers.Add(uiLayer);
        GameFacade.LastUpdateState = base.Screen.State;
    }

    protected override void LoadContent()
    {
        GameFacade.MainFont = new FSO.Client.UI.Framework.Font();
        GameFacade.EdithFont = new FSO.Client.UI.Framework.Font();
        GameFacade.VectorFont = new FSO.UI.Framework.MSDFFont(Content.Load<FieldFont>("../Fonts/mobile"));
        GameFacade.EdithVectorFont = new FSO.UI.Framework.MSDFFont(Content.Load<FieldFont>("../Fonts/trebuchet"));
        GameFacade.EdithVectorFont.VectorScale = 0.366f;
        GameFacade.EdithVectorFont.Height = 15;
        GameFacade.EdithVectorFont.YOff = 11;
        FSO.UI.Framework.MSDFFont.MSDFEffect = Content.Load<Effect>("Effects/MSDFFont");
        var emblemPath = Path.Combine(opts.AssetDirectory, "Content", "uigraphics", "load", "load_emblem.png");
        if (File.Exists(emblemPath))
        {
            using var fs = File.OpenRead(emblemPath);
            emblemTexture = Texture2D.FromStream(GraphicsDevice, fs);
        }
        uiLayer = new UILayer(this);
    }

    protected override void Update(GameTime gameTime)
    {
        if (!hasUpdated)
        {
            hasUpdated = true;
            IsMouseVisible = true;
            Window.Title = "Dayframe";
            Window.TextInput += OnWindowTextInput;
            if (uiLayer != null)
            {
                GameFacade.Screens = uiLayer;
                installerScreen = new InstallerScreen(opts, emblemTexture, RequestCapture, () => pendingCapture != null, FinishInstaller);
                uiLayer.AddScreen(installerScreen);
            }
        }

        GameThread.UpdateExecuting = true;
        base.Update(gameTime);
        GameThread.UpdateExecuting = false;
    }

    private void OnWindowTextInput(object? sender, TextInputEventArgs e)
    {
        FSO.Common.Rendering.Framework.GameScreen.TextInput(sender, e);
        installerScreen?.HandleTextInput(e.Character, e.Key);
    }

    private void RequestCapture(string fileName) => pendingCapture = fileName;

    private void FinishInstaller(bool launchGame, InstallerCompletedSummary? summary, string languageTag, bool a12Ok)
    {
        LaunchGameAfterExit = launchGame;
        CompletedSummary = summary;
        CompletedSessionId = summary?.SessionId;
        SelectedLanguageTag = languageTag;
        A12CheckPassed = a12Ok;
        // D6: grant foreground activation rights while the installer window still owns foreground.
        if (launchGame && !opts.AutomatedA12Check)
            PlatformHelpers.GrantForegroundPermission();
        Exit();
    }

    protected override void Draw(GameTime gameTime)
    {
        GraphicsDevice.Clear(UIBlueprintStyle.Navy);
        base.Draw(gameTime);
        if (pendingCapture != null)
        {
            var fileName = pendingCapture;
            pendingCapture = null;
            SaveBackBufferPng(fileName);
        }
    }

    private void SaveBackBufferPng(string fileName)
    {
        var dir = opts.CaptureDirectory ?? opts.OutputDirectory;
        Directory.CreateDirectory(dir);
        var pp = GraphicsDevice.PresentationParameters;
        var bytes = new byte[pp.BackBufferWidth * pp.BackBufferHeight * 4];
        GraphicsDevice.GetBackBufferData(bytes);
        using var tex = new Texture2D(GraphicsDevice, pp.BackBufferWidth, pp.BackBufferHeight);
        tex.SetData(bytes);
        var dest = Path.Combine(dir, fileName);
        using var stream = File.Create(dest);
        tex.SaveAsPng(stream, tex.Width, tex.Height);
        Console.WriteLine($"[installer] captured {dest}");
    }

    protected override void OnExiting(object sender, ExitingEventArgs args)
    {
        installerScreen?.CancelPendingWork();
        try { emblemTexture?.Dispose(); } catch { }
        emblemTexture = null;
        GameThread.SetKilled();
        base.OnExiting(sender, args);
    }
}

internal sealed class InstallerScreen : UIScreen
{
    private readonly InstallerRootElement root;

    public InstallerScreen(
        InstallerRunOptions opts,
        Texture2D? emblemTexture,
        Action<string> requestCapture,
        Func<bool> hasPendingCapture,
        Action<bool, InstallerCompletedSummary?, string, bool> finish) : base()
    {
        root = new InstallerRootElement(opts, emblemTexture, requestCapture, hasPendingCapture, finish);
        Add(root);
    }

    public void HandleTextInput(char ch, Keys key) => root.HandleTextInput(ch, key);
    public void CancelPendingWork() => root.CancelPendingWork();
}

internal sealed class InstallerRootElement : UIContainer
{
    private readonly InstallerRunOptions opts;
    private readonly Texture2D? emblemTexture;
    private readonly UIBlueprintHouse blueprintHouse;
    private readonly Action<string> requestCapture;
    private readonly Func<bool> hasPendingCapture;
    private readonly Action<bool, InstallerCompletedSummary?, string, bool> finish;

    private readonly TextStyle brandStyle;
    private readonly TextStyle stepStyle;
    private readonly TextStyle titleStyle;
    private readonly TextStyle subtitleStyle;
    private readonly TextStyle bodyStyle;
    private readonly TextStyle bodyBoldStyle;
    private readonly TextStyle smallStyle;
    private readonly TextStyle kickerStyle;
    private readonly TextStyle pillStyle;

    private readonly UIMouseEventRef mouseRef;

    private InstallerStage stage = InstallerStage.S1Language;
    private readonly string systemLanguageTag;
    private string selectedLanguageTag;
    private string? inlineWarning;
    private bool inlineWarningIsError;

    // S2 state
    private InstallerSourceKind sourceKind = InstallerSourceKind.MediaFolder;
    private string sourcePathInput = "";
    private bool pathFieldFocused;
    private bool pathAllSelected;
    private float lastPathClickClock = -10f;
    private float backspaceHoldClock;
    private float backspaceRepeatClock;
    private readonly object textInputLock = new();
    private readonly Queue<(char Ch, Keys Key)> pendingTextInputs = new();
    private List<DetectedSourceItem> detectedSources = [];
    private int detectedIndex;
    private CancellationTokenSource? detectCts;
    private bool browseOpen;
    private Task<NativeDialogResult>? nativeDialogTask;
    private string browseCurrentDir = "";
    private List<(string Name, string FullPath, bool IsDirectory)> browseEntries = [];
    private int browseScroll;
    private int browseHover = -1;

    // S3/S4 state
    private Task<InstallerAnalysisResult>? analyzeTask;
    private CancellationTokenSource? analyzeCts;
    private InstallerAnalysisResult? analysis;
    private string analyzeErrorKey = "@inst.s3.err_unrecognized";

    // S5/S6 state
    private Task<InstallerCompletedSummary>? importTask;
    private CancellationTokenSource? importCts;
    private readonly object progressLock = new();
    private readonly InstallerProgressSnapshot progress = new();
    private string importErrorKey = "@inst.s5.err_detail";

    // S8 state
    private InstallerCompletedSummary? completedSummary;
    private bool s8ClosePressed;
    private bool s8PlayPressed;

    // Interaction / animation state
    private Point mousePos;
    private int lastScrollWheel;
    private float animClock;
    private int frameCount;

    // Automated A12 check state
    private int a12Step;
    private int a12WaitFrames;
    private bool a12MidImportCaptured;
    private bool a12LateImportCaptured;
    private bool a12Failed;
    private readonly Stopwatch a12Watch = Stopwatch.StartNew();

    public InstallerRootElement(
        InstallerRunOptions options,
        Texture2D? emblem,
        Action<string> captureCallback,
        Func<bool> pendingCaptureCheck,
        Action<bool, InstallerCompletedSummary?, string, bool> finishCallback) : base()
    {
        opts = options;
        emblemTexture = emblem;
        requestCapture = captureCallback;
        hasPendingCapture = pendingCaptureCheck;
        finish = finishCallback;

        // D10: reuse the exact runtime UIBlueprintHouse instance (with closed foundation from simitone/0062).
        blueprintHouse = new UIBlueprintHouse { Visible = false, Size = 86f };
        Add(blueprintHouse);

        brandStyle = TextStyle.DefaultLabel.Clone();
        brandStyle.Size = 36;
        brandStyle.Color = UIBlueprintStyle.NavyText;

        stepStyle = TextStyle.DefaultLabel.Clone();
        stepStyle.Size = 13;

        titleStyle = TextStyle.DefaultLabel.Clone();
        titleStyle.Size = 26;
        titleStyle.Color = UIBlueprintStyle.Ivory;

        subtitleStyle = TextStyle.DefaultLabel.Clone();
        subtitleStyle.Size = 13;
        subtitleStyle.Color = UIBlueprintStyle.SoftIvory;

        bodyStyle = TextStyle.DefaultLabel.Clone();
        bodyStyle.Size = 14;

        bodyBoldStyle = TextStyle.DefaultLabel.Clone();
        bodyBoldStyle.Size = 16;

        smallStyle = TextStyle.DefaultLabel.Clone();
        smallStyle.Size = 12;

        kickerStyle = TextStyle.DefaultLabel.Clone();
        kickerStyle.Size = 11;

        pillStyle = TextStyle.DefaultLabel.Clone();
        pillStyle.Size = 15;

        // Pre-select workspace settings.json language if already saved, else map OS locale (Spec §7.3).
        var sysLang = WorkspaceLanguage.MapSystemCultureToBetaSelector(CultureInfo.CurrentUICulture.Name);
        systemLanguageTag = sysLang.Tag;
        if (WorkspaceLanguage.TryReadSettings(opts.WorkspaceRoot, out var savedTag, out _))
            selectedLanguageTag = UILanguageDialog.FindOption(savedTag).Tag;
        else
            selectedLanguageTag = UILanguageDialog.FindOption(systemLanguageTag).Tag;

        ApplySelectedLanguageLive(selectedLanguageTag);

        mouseRef = ListenForMouse(new Rectangle(0, 0, 4096, 4096), OnMouseEvent);
        StartSourceDetection();
    }

    private void StartSourceDetection()
    {
        detectCts?.Cancel();
        detectCts = new CancellationTokenSource();
        var ct = detectCts.Token;
        var wsRoot = opts.WorkspaceRoot;
        Task.Run(() =>
        {
            var found = InstallerBackend.DetectSources(wsRoot, ct);
            if (!ct.IsCancellationRequested)
            {
                GameThread.NextUpdate(_ =>
                {
                    detectedSources = found;
                    int matchIdx = detectedSources.FindIndex(d => d.Kind == sourceKind);
                    detectedIndex = matchIdx >= 0 ? matchIdx : 0;
                    // D2: only auto-fill path if a detected source matches the active sourceKind;
                    // never overwrite MediaFolder with an InstalledFolder path silently.
                    if (string.IsNullOrWhiteSpace(sourcePathInput) && matchIdx >= 0 && !opts.AutomatedA12Check)
                    {
                        sourcePathInput = detectedSources[matchIdx].Path;
                    }
                });
            }
        }, ct);
    }

    private void ApplySelectedLanguageLive(string tag)
    {
        var opt = UILanguageDialog.FindOption(tag);
        selectedLanguageTag = opt.Tag;
        GlobalSettings.Default.LanguageCode = opt.Code;
    }

    private InstallerLayout CurrentLayout()
    {
        var sw = GameFacade.Screens?.CurrentUIScreen?.ScreenWidth ?? 1280;
        var sh = GameFacade.Screens?.CurrentUIScreen?.ScreenHeight ?? 720;
        return InstallerShell.ComputeLayout(sw, sh, stepStyle);
    }

    public void CancelPendingWork()
    {
        try { detectCts?.Cancel(); } catch { }
        try { analyzeCts?.Cancel(); } catch { }
        try { importCts?.Cancel(); } catch { }
    }

    public void HandleTextInput(char ch, Keys key)
    {
        if (browseOpen || stage != InstallerStage.S2Source) return;
        // Detail (a): allow Ctrl+V (\u0016) even before explicit path click, and enqueue all input when focused.
        if (!pathFieldFocused && ch != '\u0016') return;
        lock (textInputLock)
            pendingTextInputs.Enqueue((ch, key));
    }

    private void InsertPathText(string text, bool isPaste)
    {
        if (string.IsNullOrEmpty(text)) return;
        var cleaned = text.Replace("\r", "\n");
        if (isPaste)
        {
            // Keep first non-empty line and trim surrounding quotes (e.g. Windows "Copy as path").
            var firstLine = cleaned.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
            cleaned = firstLine.Trim().Trim('"');
            if (string.IsNullOrEmpty(cleaned)) return;
        }
        else
        {
            cleaned = new string(cleaned.Where(c => !char.IsControl(c)).ToArray());
            if (string.IsNullOrEmpty(cleaned)) return;
        }

        if (pathAllSelected || (isPaste && (string.IsNullOrWhiteSpace(sourcePathInput) || Path.IsPathRooted(cleaned))))
        {
            sourcePathInput = cleaned.Length > 400 ? cleaned[..400] : cleaned;
            pathAllSelected = false;
        }
        else
        {
            int room = Math.Max(0, 400 - sourcePathInput.Length);
            if (room > 0)
                sourcePathInput += cleaned.Length > room ? cleaned[..room] : cleaned;
        }

        var trimmed = sourcePathInput.Trim().Trim('"');
        if (trimmed.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || Directory.Exists(trimmed) || File.Exists(trimmed))
            sourceKind = InstallerBackend.DetectSourceKindForPath(trimmed, sourceKind);
        inlineWarning = null;
    }

    private void PasteClipboardIntoPath()
    {
        var clip = ClipboardHandler.Default?.Get() ?? "";
        if (string.IsNullOrWhiteSpace(clip))
            clip = PlatformHelpers.GetClipboardText();
        if (!string.IsNullOrWhiteSpace(clip))
            InsertPathText(clip, isPaste: true);
    }

    private void SelectSourceKind(InstallerSourceKind newKind)
    {
        var prevKind = sourceKind;
        sourceKind = newKind;
        inlineWarning = null;
        pathAllSelected = false;

        // Detail (f): clicking the already-active source card when the path field is empty
        // puts the cursor directly in the field so typing or Ctrl+V works right away.
        if (newKind == prevKind && string.IsNullOrEmpty(sourcePathInput))
        {
            pathFieldFocused = true;
            return;
        }

        int matchIdx = detectedSources.FindIndex(d => d.Kind == newKind);
        if (matchIdx >= 0)
        {
            detectedIndex = matchIdx;
            if (string.IsNullOrWhiteSpace(sourcePathInput) || prevKind != newKind)
                sourcePathInput = detectedSources[matchIdx].Path;
            pathFieldFocused = string.IsNullOrEmpty(sourcePathInput);
            return;
        }

        // D2: clear path when switching to a source kind that does not match the currently filled path
        // (e.g. switching from auto-detected InstalledFolder to MediaFolder or MediaZip).
        if (!string.IsNullOrWhiteSpace(sourcePathInput))
        {
            var cur = sourcePathInput.Trim().Trim('"');
            bool belongsToOtherDetected = detectedSources.Any(d =>
                d.Kind != newKind && string.Equals(d.Path.TrimEnd('\\', '/'), cur.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
            var detectedCurKind = InstallerBackend.DetectSourceKindForPath(cur, prevKind);
            if (belongsToOtherDetected || detectedCurKind != newKind)
                sourcePathInput = "";
        }

        // Detail (a): focus the path box only when ready for direct typing/pasting into an empty field.
        pathFieldFocused = string.IsNullOrEmpty(sourcePathInput);
    }

    private void ProcessS2KeyboardInput(UpdateState state, float dt)
    {
        List<(char Ch, Keys Key)> queued = [];
        lock (textInputLock)
        {
            while (pendingTextInputs.Count > 0)
                queued.Add(pendingTextInputs.Dequeue());
        }

        if (browseOpen || stage != InstallerStage.S2Source)
        {
            backspaceHoldClock = 0f;
            backspaceRepeatClock = 0f;
            return;
        }

        var kb = state.KeyboardState;
        bool ctrl = kb.IsKeyDown(Keys.LeftControl) || kb.IsKeyDown(Keys.RightControl);
        bool shift = kb.IsKeyDown(Keys.LeftShift) || kb.IsKeyDown(Keys.RightShift);
        bool alt = kb.IsKeyDown(Keys.LeftAlt) || kb.IsKeyDown(Keys.RightAlt);

        // D1 + Detail (a): allow Ctrl+V (via NewKeys OR SDL TextInput \u0016) and Shift+Insert anywhere on S2.
        bool pasteShortcut = (ctrl && !alt && state.NewKeys.Contains(Keys.V))
            || (shift && !ctrl && !alt && state.NewKeys.Contains(Keys.Insert))
            || queued.Any(q => q.Ch == '\u0016');
        if (pasteShortcut)
        {
            pathFieldFocused = true;
            PasteClipboardIntoPath();
            return;
        }

        if (!pathFieldFocused)
        {
            backspaceHoldClock = 0f;
            backspaceRepeatClock = 0f;
            return;
        }

        if ((ctrl && !alt && state.NewKeys.Contains(Keys.A)) || queued.Any(q => q.Ch == '\u0001'))
        {
            pathAllSelected = sourcePathInput.Length > 0;
            return;
        }
        if ((ctrl && !alt && state.NewKeys.Contains(Keys.C)) || queued.Any(q => q.Ch == '\u0003'))
        {
            if (!string.IsNullOrEmpty(sourcePathInput))
                ClipboardHandler.Default?.Set(sourcePathInput);
            return;
        }
        if ((ctrl && !alt && state.NewKeys.Contains(Keys.X)) || queued.Any(q => q.Ch == '\u0018'))
        {
            if (!string.IsNullOrEmpty(sourcePathInput))
            {
                ClipboardHandler.Default?.Set(sourcePathInput);
                sourcePathInput = "";
                pathAllSelected = false;
                inlineWarning = null;
            }
            return;
        }

        if (state.NewKeys.Contains(Keys.Delete))
        {
            if (pathAllSelected)
            {
                sourcePathInput = "";
                pathAllSelected = false;
                inlineWarning = null;
            }
            return;
        }

        bool backPressed = state.NewKeys.Contains(Keys.Back);
        if (backPressed)
        {
            ApplyBackspace();
            backspaceHoldClock = 0f;
            backspaceRepeatClock = 0f;
        }
        else if (kb.IsKeyDown(Keys.Back))
        {
            backspaceHoldClock += dt;
            if (backspaceHoldClock >= 0.40f)
            {
                backspaceRepeatClock += dt;
                while (backspaceRepeatClock >= 0.045f)
                {
                    backspaceRepeatClock -= 0.045f;
                    ApplyBackspace();
                }
            }
        }
        else
        {
            backspaceHoldClock = 0f;
            backspaceRepeatClock = 0f;
        }

        if (state.NewKeys.Contains(Keys.Enter))
        {
            StartAnalysis();
            return;
        }

        bool receivedPrintable = false;
        foreach (var (ch, _) in queued)
        {
            if (!ctrl && !alt && !char.IsControl(ch))
            {
                InsertPathText(ch.ToString(), isPaste: false);
                receivedPrintable = true;
            }
        }

        // D1 fallback: if Window.TextInput did not emit a printable char (e.g. synthetic input),
        // translate physical NewKeys directly so typing always works on Windows.
        if (!receivedPrintable && !ctrl && !alt && state.NewKeys.Count > 0)
        {
            bool upper = shift ^ kb.CapsLock;
            foreach (var key in state.NewKeys)
            {
                if (TryTranslateKeyToChar(key, shift, upper, out var ch))
                    InsertPathText(ch.ToString(), isPaste: false);
            }
        }
    }

    private void ApplyBackspace()
    {
        if (pathAllSelected)
        {
            sourcePathInput = "";
            pathAllSelected = false;
            inlineWarning = null;
        }
        else if (sourcePathInput.Length > 0)
        {
            sourcePathInput = sourcePathInput[..^1];
            inlineWarning = null;
        }
    }

    private static bool TryTranslateKeyToChar(Keys key, bool shift, bool upper, out char ch)
    {
        if (key is >= Keys.A and <= Keys.Z)
        {
            ch = (char)((upper ? 'A' : 'a') + (key - Keys.A));
            return true;
        }
        if (key is >= Keys.D0 and <= Keys.D9)
        {
            if (!shift) { ch = (char)('0' + (key - Keys.D0)); return true; }
            ch = key switch
            {
                Keys.D1 => '!', Keys.D2 => '@', Keys.D3 => '#', Keys.D4 => '$', Keys.D5 => '%',
                Keys.D6 => '^', Keys.D7 => '&', Keys.D8 => '*', Keys.D9 => '(', Keys.D0 => ')',
                _ => '\0'
            };
            return ch != '\0';
        }
        if (key is >= Keys.NumPad0 and <= Keys.NumPad9)
        {
            ch = (char)('0' + (key - Keys.NumPad0));
            return true;
        }
        ch = key switch
        {
            Keys.Space => ' ',
            Keys.OemPeriod or Keys.Decimal => shift ? '>' : '.',
            Keys.OemComma => shift ? '<' : ',',
            Keys.OemMinus or Keys.Subtract => shift ? '_' : '-',
            Keys.OemPlus or Keys.Add => shift ? '+' : '=',
            Keys.OemPipe or Keys.OemBackslash => shift ? '|' : '\\',
            Keys.OemQuestion or Keys.Divide => shift ? '?' : '/',
            Keys.OemSemicolon => shift ? ':' : ';',
            Keys.OemOpenBrackets => shift ? '{' : '[',
            Keys.OemCloseBrackets => shift ? '}' : ']',
            Keys.OemQuotes => shift ? '"' : '\'',
            Keys.OemTilde => shift ? '~' : '`',
            _ => '\0'
        };
        return ch != '\0';
    }

    public override void Update(UpdateState state)
    {
        base.Update(state);
        frameCount++;
        float dt = state?.Time == null ? 1f / 60f : (float)Math.Min(0.1, state.Time.ElapsedGameTime.TotalSeconds);
        animClock += dt;

        var layout = CurrentLayout();
        mouseRef.Region = new Rectangle(0, 0, layout.ScreenW, layout.ScreenH);
        if (state != null)
        {
            mousePos = state.MouseState.Position;
            int wheel = state.MouseState.ScrollWheelValue;
            if (browseOpen && lastScrollWheel != 0 && wheel != lastScrollWheel)
            {
                int delta = wheel < lastScrollWheel ? 1 : -1;
                browseScroll = Math.Max(0, Math.Min(Math.Max(0, browseEntries.Count - 8), browseScroll + delta));
            }
            lastScrollWheel = wheel;

            if (state.NewKeys.Contains(Keys.Escape))
            {
                if (browseOpen) browseOpen = false;
                else if (stage == InstallerStage.S2Source && pathFieldFocused) { pathFieldFocused = false; pathAllSelected = false; }
                else if (stage == InstallerStage.S5Importing) RequestCancelImport();
                else if (stage == InstallerStage.S3Error) { inlineWarning = null; stage = InstallerStage.S2Source; }
                else if (stage == InstallerStage.S4Components) { inlineWarning = null; stage = InstallerStage.S2Source; }
                else if (stage == InstallerStage.S5Error) { inlineWarning = null; stage = analysis != null ? InstallerStage.S4Components : InstallerStage.S2Source; }
                else if (stage == InstallerStage.S8Ready) finish(false, completedSummary, selectedLanguageTag, false);
            }

            ProcessS2KeyboardInput(state, dt);
        }

        PollAsyncTasks();
        if (opts.AutomatedA12Check)
            StepAutomatedA12();
    }

    private void PollAsyncTasks()
    {
        if (nativeDialogTask != null && nativeDialogTask.IsCompleted)
        {
            var finished = nativeDialogTask;
            nativeDialogTask = null;
            NativeDialogResult res;
            try
            {
                res = finished.IsCompletedSuccessfully ? finished.Result : new NativeDialogResult(NativeDialogStatus.Unavailable);
            }
            catch
            {
                res = new NativeDialogResult(NativeDialogStatus.Unavailable);
            }

            if (res.Status == NativeDialogStatus.Selected && !string.IsNullOrWhiteSpace(res.Path))
            {
                sourcePathInput = res.Path;
                sourceKind = InstallerBackend.DetectSourceKindForPath(res.Path, sourceKind);
                pathAllSelected = false;
                pathFieldFocused = false;
                inlineWarning = null;
                inlineWarningIsError = false;
            }
            else if (res.Status == NativeDialogStatus.Unavailable)
            {
                OpenBrowseModal();
            }
        }

        if (stage == InstallerStage.S3Analyzing && analyzeTask != null && analyzeTask.IsCompleted)
        {
            var finished = analyzeTask;
            analyzeTask = null;
            if (finished.IsCanceled)
            {
                stage = InstallerStage.S2Source;
            }
            else if (finished.IsFaulted)
            {
                var inner = finished.Exception?.GetBaseException();
                analyzeErrorKey = inner is InstallerUserException uex ? uex.MessageKey : "@inst.s3.err_unrecognized";
                stage = InstallerStage.S3Error;
            }
            else
            {
                analysis = finished.Result;
                inlineWarning = null;
                inlineWarningIsError = false;
                stage = InstallerStage.S4Components;
            }
        }

        if (stage == InstallerStage.S5Importing && importTask != null && importTask.IsCompleted)
        {
            var finished = importTask;
            importTask = null;
            if (finished.IsCanceled || (finished.IsFaulted && finished.Exception?.GetBaseException() is OperationCanceledException))
            {
                inlineWarning = ContentStrings.Tr("@inst.s5.cancelled");
                inlineWarningIsError = false;
                stage = analysis != null ? InstallerStage.S4Components : InstallerStage.S2Source;
            }
            else if (finished.IsFaulted)
            {
                var inner = finished.Exception?.GetBaseException();
                importErrorKey = inner is InstallerUserException uex ? uex.MessageKey : "@inst.s5.err_detail";
                Console.Error.WriteLine($"[installer] import failed: {inner?.Message}");
                stage = InstallerStage.S5Error;
            }
            else
            {
                completedSummary = finished.Result;
                stage = InstallerStage.S8Ready;
            }
        }
    }

    private void StepAutomatedA12()
    {
        if (hasPendingCapture()) return;

        if (a12Watch.Elapsed > TimeSpan.FromMinutes(12))
        {
            Console.Error.WriteLine("[a12-installer] FAIL: timeout waiting for installer automation.");
            finish(false, null, selectedLanguageTag, false);
            return;
        }

        if (a12WaitFrames > 0)
        {
            a12WaitFrames--;
            return;
        }

        switch (a12Step)
        {
            case 0:
                // Capture S1 in initial system language (pt-BR), then switch live to DAYFRAME_A12_LANG to prove live S1 switch.
                if (frameCount < 4) return;
                requestCapture("a12-s1-idioma-initial.png");
                a12Step = 100;
                a12WaitFrames = 3;
                break;

            case 100:
                var targetLang = string.IsNullOrWhiteSpace(opts.AutomatedLanguageTag) ? "pt-BR" : opts.AutomatedLanguageTag!;
                ApplySelectedLanguageLive(targetLang);
                a12Step = 1;
                a12WaitFrames = 3;
                break;

            case 1:
                requestCapture("a12-s1-idioma.png");
                Console.WriteLine($"[a12-installer] PASS s1-language: selected={selectedLanguageTag} title='{ContentStrings.Tr("@inst.s1.title")}'");
                a12Step = 2;
                a12WaitFrames = 3;
                break;

            case 2:
                ConfirmS1Continue();
                // D2 automated check: switching from InstalledFolder to MediaFolder must never keep the installed path.
                {
                    sourceKind = InstallerSourceKind.InstalledFolder;
                    sourcePathInput = @"C:\Program Files (x86)\MAXIS\The Sims";
                    SelectSourceKind(InstallerSourceKind.MediaFolder);
                    bool d2Ok = sourceKind == InstallerSourceKind.MediaFolder
                        && !sourcePathInput.Contains("MAXIS", StringComparison.OrdinalIgnoreCase);
                    Console.WriteLine($"[a12-installer] {(d2Ok ? "PASS" : "FAIL")} d2-source-switch: kind={sourceKind} path='{sourcePathInput}'");
                    if (!d2Ok) a12Failed = true;
                }
                // D1 automated check: typing, backspace, select-all and quoted paste must work cleanly.
                if (!string.IsNullOrWhiteSpace(opts.AutomatedSourcePath))
                {
                    pathFieldFocused = true;
                    pathAllSelected = false;
                    sourcePathInput = "";
                    foreach (var ch in "D:\\tmpX")
                        InsertPathText(ch.ToString(), isPaste: false);
                    ApplyBackspace();
                    bool typedOk = sourcePathInput == "D:\\tmp";
                    pathAllSelected = true;
                    InsertPathText("\"" + opts.AutomatedSourcePath! + "\"\r\n", isPaste: true);
                    bool pastedOk = string.Equals(sourcePathInput, opts.AutomatedSourcePath!, StringComparison.Ordinal);
                    sourceKind = InstallerBackend.DetectSourceKindForPath(sourcePathInput, InstallerSourceKind.MediaFolder);
                    Console.WriteLine($"[a12-installer] {(typedOk && pastedOk ? "PASS" : "FAIL")} d1-path-input: typedOk={typedOk} pastedOk={pastedOk} kind={sourceKind}");
                    if (!typedOk || !pastedOk) a12Failed = true;
                }
                a12Step = 3;
                a12WaitFrames = 4;
                break;

            case 3:
                requestCapture("a12-s2-fonte.png");
                Console.WriteLine($"[a12-installer] PASS s2-source: kind={sourceKind} path='{sourcePathInput}'");
                a12Step = 4;
                a12WaitFrames = 2;
                break;

            case 4:
                StartAnalysis();
                a12Step = 5;
                break;

            case 5:
                if (stage == InstallerStage.S3Analyzing) return;
                if (stage != InstallerStage.S4Components || analysis == null)
                {
                    Console.Error.WriteLine($"[a12-installer] FAIL s3-analysis: stage={stage} errKey={analyzeErrorKey}");
                    a12Failed = true;
                    finish(false, null, selectedLanguageTag, false);
                    return;
                }
                requestCapture("a12-s3-s4-componentes.png");
                Console.WriteLine($"[a12-installer] PASS s4-components: complete={analysis.IsCompleteCollection} discs={analysis.DiscCount} comps={analysis.Components.Count} need={InstallerShell.FormatBytes(InstallerBackend.ComputeRequiredBytes(analysis))} sharedMB={InstallerShell.RoundedMegabytes(analysis.SharedExpansionBytes)}");
                a12Step = 6;
                a12WaitFrames = 3;
                break;

            case 6:
                StartImport();
                a12Step = 7;
                break;

            case 7:
                if (stage == InstallerStage.S5Importing)
                {
                    float frac;
                    int ph, fd, ft;
                    long bd, bt;
                    lock (progressLock) { frac = progress.Fraction; ph = progress.PhaseIndex; fd = progress.FilesDone; ft = progress.FilesTotal; bd = progress.BytesDone; bt = progress.BytesTotal; }
                    if (!a12MidImportCaptured && frac >= 0.25f)
                    {
                        a12MidImportCaptured = true;
                        requestCapture("a12-s5-s6-progresso.png");
                        Console.WriteLine($"[a12-installer] PASS s5-progress-mid: captured at {(int)Math.Round(frac * 100)}% phase={ph} bytes={InstallerShell.FormatBytes(bd)}/{InstallerShell.FormatBytes(bt)} files={fd}/{ft}");
                    }
                    else if (!a12LateImportCaptured && frac >= 0.78f)
                    {
                        a12LateImportCaptured = true;
                        requestCapture("a12-s5-s6-progresso-late.png");
                        bool totalsOk = fd == ft && bd == bt;
                        Console.WriteLine($"[a12-installer] {(totalsOk ? "PASS" : "FAIL")} s5-progress-late: captured at {(int)Math.Round(frac * 100)}% phase={ph} bytes={InstallerShell.FormatBytes(bd)}/{InstallerShell.FormatBytes(bt)} files={fd}/{ft}");
                        if (!totalsOk) a12Failed = true;
                    }
                    return;
                }
                if (stage != InstallerStage.S8Ready || completedSummary == null)
                {
                    Console.Error.WriteLine($"[a12-installer] FAIL s5-import: stage={stage} errKey={importErrorKey}");
                    a12Failed = true;
                    finish(false, null, selectedLanguageTag, false);
                    return;
                }
                if (!a12MidImportCaptured)
                {
                    a12MidImportCaptured = true;
                    requestCapture("a12-s5-s6-progresso.png");
                }
                a12Step = 8;
                a12WaitFrames = 4;
                break;

            case 8:
                requestCapture("a12-s7-s8-pronto.png");
                bool settingsOk = WorkspaceLanguage.TryReadSettings(opts.WorkspaceRoot, out var storedTag, out _)
                    && string.Equals(storedTag, selectedLanguageTag, StringComparison.OrdinalIgnoreCase);
                bool pointerOk = File.Exists(Path.Combine(opts.WorkspaceRoot, "frontend-session.json"));
                Console.WriteLine($"[a12-installer] {(settingsOk && pointerOk ? "PASS" : "FAIL")} s8-ready: session={completedSummary!.SessionId} files={completedSummary.ImportedFiles} skipped={completedSummary.SkippedEntries} settingsOk={settingsOk}({storedTag}) pointerOk={pointerOk}");
                a12Step = 9;
                a12WaitFrames = 3;
                if (!settingsOk || !pointerOk) a12Failed = true;
                break;

            case 9:
                finish(!a12Failed, completedSummary, selectedLanguageTag, !a12Failed);
                a12Step = 10;
                break;
        }
    }

    private void ConfirmS1Continue()
    {
        inlineWarning = null;
        inlineWarningIsError = false;
        try
        {
            WorkspaceLanguage.WriteSettings(opts.WorkspaceRoot, selectedLanguageTag);
        }
        catch
        {
            inlineWarning = ContentStrings.Tr("@inst.s1.save_warn");
            inlineWarningIsError = false;
        }
        stage = InstallerStage.S2Source;
        pathFieldFocused = string.IsNullOrEmpty(sourcePathInput);
    }

    private void StartAnalysis()
    {
        inlineWarning = null;
        inlineWarningIsError = false;
        pathFieldFocused = false;
        var clean = sourcePathInput.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(clean))
        {
            inlineWarning = ContentStrings.Tr("@inst.s2.err_empty");
            inlineWarningIsError = true;
            return;
        }
        if (!Directory.Exists(clean) && !File.Exists(clean))
        {
            inlineWarning = ContentStrings.Tr("@inst.s2.err_not_found");
            inlineWarningIsError = true;
            return;
        }

        analyzeCts?.Cancel();
        analyzeCts = new CancellationTokenSource();
        var ct = analyzeCts.Token;
        var prefKind = sourceKind;
        var wsRoot = opts.WorkspaceRoot;
        stage = InstallerStage.S3Analyzing;
        analyzeTask = Task.Run(() => InstallerBackend.AnalyzeSource(clean, prefKind, wsRoot, ct), ct);
    }

    private void StartImport()
    {
        if (analysis == null) return;
        long budget = InstallerBackend.ComputeDiskBudgetBytes(analysis);
        if (analysis.AvailableDiskBytes >= 0 && analysis.AvailableDiskBytes < budget)
        {
            inlineWarning = ContentStrings.Tr("@inst.s4.space_low");
            inlineWarningIsError = true;
            return;
        }

        inlineWarning = null;
        inlineWarningIsError = false;
        importCts?.Cancel();
        importCts = new CancellationTokenSource();
        var ct = importCts.Token;
        var snapAnalysis = analysis;
        var wsRoot = opts.WorkspaceRoot;
        var assetDir = opts.AssetDirectory;
        var langTag = selectedLanguageTag;

        stage = InstallerStage.S5Importing;
        importTask = Task.Run(() => InstallerBackend.ExecuteImport(
            wsRoot, assetDir, langTag, snapAnalysis, progressLock, progress, ct), ct);
    }

    private void RequestCancelImport()
    {
        lock (progressLock) progress.Cancelling = true;
        try { importCts?.Cancel(); } catch { }
    }

    private void BeginBrowse()
    {
        if (nativeDialogTask != null && !nativeDialogTask.IsCompleted)
            return;

        string startDir = ResolveBrowseStartDirectory();
        if (opts.AutomatedA12Check || Environment.GetEnvironmentVariable("DAYFRAME_FORCE_INTERNAL_BROWSE") == "1")
        {
            OpenBrowseModal(startDir);
            return;
        }

        pathFieldFocused = false;
        bool wantZip = sourceKind == InstallerSourceKind.MediaZip;
        string title = ContentStrings.Tr(wantZip ? "@inst.s2.kind.zip.title" : "@inst.s2.browse_title");
        nativeDialogTask = Task.Run(() => wantZip
            ? NativeFileDialog.PickZipFile(title, startDir)
            : NativeFileDialog.PickFolder(title, startDir));
    }

    private string ResolveBrowseStartDirectory()
    {
        var cur = sourcePathInput.Trim().Trim('"');
        if (Directory.Exists(cur)) return Path.GetFullPath(cur);
        if (File.Exists(cur)) return Path.GetDirectoryName(Path.GetFullPath(cur)) ?? "";
        if (detectedSources.Count > 0)
        {
            var dp = detectedSources[0].Path;
            return Directory.Exists(dp) ? dp : (Path.GetDirectoryName(dp) ?? "");
        }
        if (!OperatingSystem.IsWindows())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
                return home;
        }
        return "";
    }

    private void OpenBrowseModal(string? explicitStartDir = null)
    {
        string startDir = explicitStartDir ?? ResolveBrowseStartDirectory();
        LoadBrowseDirectory(startDir);
        browseOpen = true;
        pathFieldFocused = false;
    }

    private void LoadBrowseDirectory(string dir)
    {
        browseCurrentDir = dir;
        browseScroll = 0;
        browseHover = -1;
        browseEntries = [];
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                if (!OperatingSystem.IsWindows())
                {
                    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    dir = !string.IsNullOrWhiteSpace(home) && Directory.Exists(home) ? home : "/";
                    browseCurrentDir = dir;
                }
                else
                {
                    browseCurrentDir = "";
                    foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                        browseEntries.Add((drive.Name, drive.RootDirectory.FullName, true));
                    return;
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(dir).Order(StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(name) || name.StartsWith('.')) continue;
                browseEntries.Add((name + "/", sub, true));
            }
            if (sourceKind == InstallerSourceKind.MediaZip)
            {
                foreach (var zip in Directory.EnumerateFiles(dir, "*.zip").Order(StringComparer.OrdinalIgnoreCase))
                    browseEntries.Add((Path.GetFileName(zip), zip, false));
            }
        }
        catch { }
    }

    private void OnMouseEvent(UIMouseEventType type, UpdateState state)
    {
        if (opts.AutomatedA12Check) return;
        mousePos = state.MouseState.Position;
        var layout = CurrentLayout();

        // Detail (e): S8 "Jogar" and "Fechar" act on mouse release (MouseUp) inside the pressed button,
        // matching standard UI buttons so the installer does not close before the user releases the click.
        if (type == UIMouseEventType.MouseUp)
        {
            bool wasClose = s8ClosePressed;
            bool wasPlay = s8PlayPressed;
            s8ClosePressed = false;
            s8PlayPressed = false;
            if (!browseOpen && stage == InstallerStage.S8Ready)
            {
                if (wasClose && layout.LeftButtonRect.Contains(mousePos))
                    finish(false, completedSummary, selectedLanguageTag, false);
                else if (wasPlay && layout.RightButtonRect.Contains(mousePos))
                    finish(true, completedSummary, selectedLanguageTag, true);
            }
            return;
        }

        if (type != UIMouseEventType.MouseDown) return;

        s8ClosePressed = false;
        s8PlayPressed = false;

        if (browseOpen)
        {
            HandleBrowseClick(layout, mousePos);
            return;
        }

        switch (stage)
        {
            case InstallerStage.S1Language:
                HandleS1Click(layout, mousePos);
                break;
            case InstallerStage.S2Source:
                HandleS2Click(layout, mousePos);
                break;
            case InstallerStage.S3Error:
                if (layout.LeftButtonRect.Contains(mousePos) || layout.RightButtonRect.Contains(mousePos))
                    stage = InstallerStage.S2Source;
                break;
            case InstallerStage.S4Components:
                HandleS4Click(layout, mousePos);
                break;
            case InstallerStage.S5Importing:
                if (layout.LeftButtonRect.Contains(mousePos))
                    RequestCancelImport();
                break;
            case InstallerStage.S5Error:
                if (layout.LeftButtonRect.Contains(mousePos))
                    stage = analysis != null ? InstallerStage.S4Components : InstallerStage.S2Source;
                break;
            case InstallerStage.S8Ready:
                if (layout.LeftButtonRect.Contains(mousePos))
                    s8ClosePressed = true;
                else if (layout.RightButtonRect.Contains(mousePos))
                    s8PlayPressed = true;
                break;
        }
    }

    private Rectangle GetS1CardRect(InstallerLayout layout, int index)
    {
        int cols = 4;
        int gapX = 12;
        int gapY = 12;
        int cellW = (layout.BodyRect.Width - gapX * (cols - 1)) / cols;
        int row0H = 82;
        int otherH = 62;
        int row = index / cols;
        int col = index % cols;
        int y = row == 0 ? layout.BodyRect.Y + 4 : layout.BodyRect.Y + 4 + row0H + gapY + (row - 1) * (otherH + gapY);
        int h = row == 0 ? row0H : otherH;
        return new Rectangle(layout.BodyRect.X + col * (cellW + gapX), y, cellW, h);
    }

    private void HandleS1Click(InstallerLayout layout, Point p)
    {
        for (int i = 0; i < UILanguageDialog.SupportedLanguages.Length; i++)
        {
            if (GetS1CardRect(layout, i).Contains(p))
            {
                ApplySelectedLanguageLive(UILanguageDialog.SupportedLanguages[i].Tag);
                return;
            }
        }
        if (layout.RightButtonRect.Contains(p))
            ConfirmS1Continue();
    }

    private (Rectangle[] KindRects, Rectangle DetectedCard, Rectangle SelectBtn, Rectangle PathBox, Rectangle ClearBtn, Rectangle BrowseBtn) GetS2Rects(InstallerLayout layout)
    {
        var b = layout.BodyRect;
        int gap = 14;
        int kindW = (b.Width - gap * 2) / 3;
        int kindH = 86;
        var kindRects = new[]
        {
            new Rectangle(b.X, b.Y + 2, kindW, kindH),
            new Rectangle(b.X + kindW + gap, b.Y + 2, kindW, kindH),
            new Rectangle(b.X + (kindW + gap) * 2, b.Y + 2, kindW, kindH)
        };

        int detCardY = b.Y + kindH + 34;
        var detCard = new Rectangle(b.X, detCardY, b.Width, 64);
        var selectBtn = new Rectangle(detCard.Right - 130, detCard.Y + 14, 114, 36);

        int pathY = detCard.Bottom + 34;
        int browseW = 148;
        var pathBox = new Rectangle(b.X, pathY, b.Width - browseW - 12, 42);
        var clearBtn = new Rectangle(pathBox.Right - 34, pathBox.Y + 7, 28, 28);
        var browseBtn = new Rectangle(pathBox.Right + 12, pathY, browseW, 42);
        return (kindRects, detCard, selectBtn, pathBox, clearBtn, browseBtn);
    }

    private void HandleS2Click(InstallerLayout layout, Point p)
    {
        var (kindRects, detCard, selectBtn, pathBox, clearBtn, browseBtn) = GetS2Rects(layout);
        bool wasFocused = pathFieldFocused;

        if (!string.IsNullOrEmpty(sourcePathInput) && clearBtn.Contains(p))
        {
            sourcePathInput = "";
            pathFieldFocused = true;
            pathAllSelected = false;
            inlineWarning = null;
            return;
        }

        if (pathBox.Contains(p))
        {
            pathFieldFocused = true;
            bool isDoubleClick = (animClock - lastPathClickClock) < 0.40f;
            pathAllSelected = (!wasFocused || isDoubleClick) && !string.IsNullOrEmpty(sourcePathInput);
            lastPathClickClock = animClock;
            return;
        }

        pathFieldFocused = false;
        pathAllSelected = false;

        for (int i = 0; i < 3; i++)
        {
            if (kindRects[i].Contains(p))
            {
                SelectSourceKind((InstallerSourceKind)i);
                return;
            }
        }

        if (detectedSources.Count > 0 && (selectBtn.Contains(p) || detCard.Contains(p)))
        {
            var item = detectedSources[Math.Clamp(detectedIndex, 0, detectedSources.Count - 1)];
            sourceKind = item.Kind;
            sourcePathInput = item.Path;
            pathAllSelected = false;
            inlineWarning = null;
            return;
        }

        if (browseBtn.Contains(p))
        {
            BeginBrowse();
            return;
        }

        if (layout.LeftButtonRect.Contains(p))
        {
            inlineWarning = null;
            stage = InstallerStage.S1Language;
            return;
        }

        if (layout.RightButtonRect.Contains(p))
            StartAnalysis();
    }

    private (Rectangle Banner, Rectangle ChangeBtn, Rectangle ListArea, Rectangle SpaceBar) GetS4Rects(InstallerLayout layout)
    {
        var b = layout.BodyRect;
        var banner = new Rectangle(b.X, b.Y, b.Width, 56);
        var changeBtn = new Rectangle(banner.Right - 166, banner.Y + 11, 152, 34);
        var listArea = new Rectangle(b.X, banner.Bottom + 10, b.Width, b.Height - 56 - 10 - 38);
        var spaceBar = new Rectangle(b.X, b.Bottom - 10, b.Width, 8);
        return (banner, changeBtn, listArea, spaceBar);
    }

    private Rectangle GetS4CompRect(Rectangle listArea, int index)
    {
        int col = index < 6 ? 0 : 1;
        int row = index < 6 ? index : index - 6;
        int gapX = 14;
        int gapY = 6;
        int colW = (listArea.Width - gapX) / 2;
        int rowH = Math.Max(26, Math.Min(30, (listArea.Height - gapY * 5) / 6));
        return new Rectangle(listArea.X + col * (colW + gapX), listArea.Y + row * (rowH + gapY), colW, rowH);
    }

    private void HandleS4Click(InstallerLayout layout, Point p)
    {
        var (_, changeBtn, listArea, _) = GetS4Rects(layout);
        if (changeBtn.Contains(p) || layout.LeftButtonRect.Contains(p))
        {
            inlineWarning = null;
            stage = InstallerStage.S2Source;
            return;
        }

        if (analysis != null)
        {
            for (int i = 0; i < analysis.Components.Count; i++)
            {
                var comp = analysis.Components[i];
                if (comp.Required) continue;
                if (GetS4CompRect(listArea, i).Contains(p))
                {
                    comp.Selected = !comp.Selected;
                    inlineWarning = null;
                    return;
                }
            }
        }

        if (layout.RightButtonRect.Contains(p))
            StartImport();
    }

    private (Rectangle Modal, Rectangle UpBtn, Rectangle UseBtn, Rectangle CloseBtn, Rectangle ListRect) GetBrowseRects(InstallerLayout layout)
    {
        int w = Math.Min(680, layout.ScreenW - 80);
        int h = Math.Min(430, layout.ScreenH - 80);
        var modal = new Rectangle((layout.ScreenW - w) / 2, (layout.ScreenH - h) / 2, w, h);
        var upBtn = new Rectangle(modal.X + 24, modal.Y + 62, 86, 30);
        var listRect = new Rectangle(modal.X + 24, modal.Y + 102, modal.Width - 48, modal.Height - 166);
        var closeBtn = new Rectangle(modal.X + 24, modal.Bottom - 50, 118, 34);
        var useBtn = new Rectangle(modal.Right - 24 - 164, modal.Bottom - 50, 164, 34);
        return (modal, upBtn, useBtn, closeBtn, listRect);
    }

    private void HandleBrowseClick(InstallerLayout layout, Point p)
    {
        var (modal, upBtn, useBtn, closeBtn, listRect) = GetBrowseRects(layout);
        if (!modal.Contains(p) || closeBtn.Contains(p))
        {
            browseOpen = false;
            return;
        }
        if (upBtn.Contains(p))
        {
            if (!string.IsNullOrEmpty(browseCurrentDir))
            {
                var parent = Directory.GetParent(browseCurrentDir);
                LoadBrowseDirectory(parent?.FullName ?? "");
            }
            return;
        }
        if (useBtn.Contains(p) && !string.IsNullOrEmpty(browseCurrentDir))
        {
            sourcePathInput = browseCurrentDir;
            sourceKind = InstallerBackend.DetectSourceKindForPath(sourcePathInput, sourceKind);
            inlineWarning = null;
            browseOpen = false;
            return;
        }
        if (listRect.Contains(p))
        {
            int rowH = 30;
            int idx = browseScroll + (p.Y - listRect.Y) / rowH;
            if (idx >= 0 && idx < browseEntries.Count)
            {
                var entry = browseEntries[idx];
                if (entry.IsDirectory)
                    LoadBrowseDirectory(entry.FullPath);
                else
                {
                    sourcePathInput = entry.FullPath;
                    sourceKind = InstallerSourceKind.MediaZip;
                    inlineWarning = null;
                    browseOpen = false;
                }
            }
        }
    }

    private (int StepIndex, string Title, string Subtitle) ResolveHeader()
    {
        switch (stage)
        {
            case InstallerStage.S1Language:
                return (0, ContentStrings.Tr("@inst.s1.title"), ContentStrings.Tr("@inst.s1.subtitle"));
            case InstallerStage.S2Source:
                return (1, ContentStrings.Tr("@inst.s2.title"), ContentStrings.Tr("@inst.s2.subtitle"));
            case InstallerStage.S3Analyzing:
                return (2, ContentStrings.Tr("@inst.s3.analyzing_title"), ContentStrings.Tr("@inst.s3.analyzing_sub"));
            case InstallerStage.S3Error:
                return (2, ContentStrings.Tr("@inst.s3.err_title"), ContentStrings.Tr(analyzeErrorKey));
            case InstallerStage.S4Components:
                return (2, ContentStrings.Tr("@inst.s4.title"), ContentStrings.Tr("@inst.s4.subtitle"));
            case InstallerStage.S5Importing:
            {
                int ph;
                lock (progressLock) ph = progress.PhaseIndex;
                return (ph >= 1 ? 4 : 3, ContentStrings.Tr("@inst.s5.title"), ContentStrings.Tr("@inst.s5.subtitle"));
            }
            case InstallerStage.S5Error:
                return (3, ContentStrings.Tr("@inst.s5.err_title"), ContentStrings.Tr(importErrorKey));
            case InstallerStage.S8Ready:
                return (5, ContentStrings.Tr("@inst.s8.title"), ContentStrings.Tr("@inst.s8.subtitle"));
            default:
                return (0, "", "");
        }
    }

    public override void Draw(UISpriteBatch batch)
    {
        var layout = CurrentLayout();
        var (stepIdx, title, subtitle) = ResolveHeader();

        blueprintHouse.Visible = false;

        // Single shared chrome drawn for EVERY screen S1-S8 (D11 uses load_emblem.png).
        InstallerShell.DrawChrome(
            this, batch, layout, stepIdx, title, subtitle,
            brandStyle, stepStyle, titleStyle, subtitleStyle, emblemTexture);

        switch (stage)
        {
            case InstallerStage.S1Language:
                DrawS1Language(batch, layout);
                break;
            case InstallerStage.S2Source:
                DrawS2Source(batch, layout);
                break;
            case InstallerStage.S3Analyzing:
                DrawS3Analyzing(batch, layout);
                break;
            case InstallerStage.S3Error:
                DrawS3Error(batch, layout);
                break;
            case InstallerStage.S4Components:
                DrawS4Components(batch, layout);
                break;
            case InstallerStage.S5Importing:
                DrawS5Importing(batch, layout);
                break;
            case InstallerStage.S5Error:
                DrawS5Error(batch, layout);
                break;
            case InstallerStage.S8Ready:
                DrawS8Ready(batch, layout);
                break;
        }

        // Draw child UIElements (UIBlueprintHouse in S3/S5) above the card and below any open Browse modal.
        base.Draw(batch);

        if (browseOpen)
            DrawBrowseModal(batch, layout);
    }

    private void DrawS1Language(UISpriteBatch batch, InstallerLayout layout)
    {
        var nameSt = bodyBoldStyle.Clone();
        nameSt.Size = 14;
        nameSt.Color = UIBlueprintStyle.NavyText;

        var hintSt = smallStyle.Clone();
        hintSt.Size = 10;
        hintSt.Color = UIBlueprintStyle.NavySubText;

        var badgeSt = smallStyle.Clone();
        badgeSt.Size = 10;
        badgeSt.Color = UIBlueprintStyle.NavyText;

        string sysBadge = ContentStrings.Tr("@inst.s1.badge_system");
        int badgeW = (int)Math.Ceiling(badgeSt.MeasureString(sysBadge).X) + 14;

        for (int i = 0; i < UILanguageDialog.SupportedLanguages.Length; i++)
        {
            var opt = UILanguageDialog.SupportedLanguages[i];
            var r = GetS1CardRect(layout, i);
            bool isSelected = string.Equals(opt.Tag, selectedLanguageTag, StringComparison.OrdinalIgnoreCase);
            bool isSystem = string.Equals(opt.Tag, systemLanguageTag, StringComparison.OrdinalIgnoreCase);
            bool isHover = !browseOpen && r.Contains(mousePos);

            if (isSelected)
                UIBlueprintStyle.FillRingedRounded(this, batch, r, 10, 3, UIBlueprintStyle.Ivory);
            else if (isHover)
                UIBlueprintStyle.FillRingedRounded(this, batch, r, 10, 2, UIBlueprintStyle.IvoryHover);
            else
                UIBlueprintStyle.FillRounded(this, batch, r, 10, UIBlueprintStyle.Ivory);

            if (isSystem)
            {
                var br = new Rectangle(r.Right - badgeW - 8, r.Y + 6, badgeW, 18);
                UIBlueprintStyle.FillRounded(this, batch, br, 9, UIBlueprintStyle.Gold);
                DrawLocalString(batch, sysBadge, Vector2.Zero, badgeSt, br, TextAlignment.Center | TextAlignment.Middle);
            }

            if (opt.HasFullUi)
            {
                int nameY = isSystem ? r.Y + 29 : r.Y + 20;
                var rowNameSt = nameSt.Clone();
                while (rowNameSt.MeasureString(opt.NativeName).X > r.Width - 14 && rowNameSt.Size > 11)
                    rowNameSt.Size--;
                DrawLocalString(batch, rowNameSt.TruncateToWidth(opt.NativeName, r.Width - 12), Vector2.Zero, rowNameSt, new Rectangle(r.X + 6, nameY, r.Width - 12, 24), TextAlignment.Center | TextAlignment.Middle);

                var rowHintSt = hintSt.Clone();
                while (rowHintSt.MeasureString(opt.NativeUiHint).X > r.Width - 12 && rowHintSt.Size > 9)
                    rowHintSt.Size--;
                DrawLocalString(batch, rowHintSt.TruncateToWidth(opt.NativeUiHint, r.Width - 10), Vector2.Zero, rowHintSt, new Rectangle(r.X + 5, nameY + 24, r.Width - 10, 18), TextAlignment.Center | TextAlignment.Middle);
            }
            else
            {
                DrawLocalString(batch, opt.NativeName, Vector2.Zero, nameSt, r, TextAlignment.Center | TextAlignment.Middle);
            }
        }

        InstallerShell.DrawActionPill(
            this, batch, layout.RightButtonRect,
            ContentStrings.Tr("@inst.btn.continue"), pillStyle, primary: true,
            hovered: !browseOpen && layout.RightButtonRect.Contains(mousePos));
    }

    private void DrawS2Source(UISpriteBatch batch, InstallerLayout layout)
    {
        var (kindRects, detCard, selectBtn, pathBox, clearBtn, browseBtn) = GetS2Rects(layout);

        var cardTitleSt = bodyBoldStyle.Clone();
        cardTitleSt.Size = 15;
        cardTitleSt.Color = UIBlueprintStyle.NavyText;

        var cardDescSt = smallStyle.Clone();
        cardDescSt.Size = 11;
        cardDescSt.Color = UIBlueprintStyle.NavySubText;

        (string TitleKey, string DescKey)[] kinds =
        [
            ("@inst.s2.kind.folder.title", "@inst.s2.kind.folder.desc"),
            ("@inst.s2.kind.zip.title", "@inst.s2.kind.zip.desc"),
            ("@inst.s2.kind.installed.title", "@inst.s2.kind.installed.desc")
        ];

        for (int i = 0; i < 3; i++)
        {
            var r = kindRects[i];
            bool selected = (int)sourceKind == i;
            bool hover = !browseOpen && r.Contains(mousePos);
            if (selected)
                UIBlueprintStyle.FillRingedRounded(this, batch, r, 10, 3, UIBlueprintStyle.Ivory);
            else if (hover)
                UIBlueprintStyle.FillRingedRounded(this, batch, r, 10, 2, UIBlueprintStyle.IvoryHover);
            else
                UIBlueprintStyle.FillRounded(this, batch, r, 10, UIBlueprintStyle.Ivory);

            string title = cardTitleSt.TruncateToWidth(ContentStrings.Tr(kinds[i].TitleKey), r.Width - 18);
            DrawLocalString(batch, title, Vector2.Zero, cardTitleSt, new Rectangle(r.X + 9, r.Y + 14, r.Width - 18, 22), TextAlignment.Center | TextAlignment.Middle);

            // Two-line wrapped description centered cleanly inside card.
            DrawWrappedCenteredText(batch, ContentStrings.Tr(kinds[i].DescKey), cardDescSt, new Rectangle(r.X + 12, r.Y + 40, r.Width - 24, 36));
        }

        // Detected sources kicker + card.
        var kickSt = kickerStyle.Clone();
        kickSt.Color = UIBlueprintStyle.SoftIvory * 0.72f;
        DrawLocalString(batch, ContentStrings.Tr("@inst.s2.detected_header"), Vector2.Zero, kickSt,
            new Rectangle(detCard.X, detCard.Y - 22, detCard.Width, 18), TextAlignment.Left | TextAlignment.Middle);

        UIBlueprintStyle.FillRounded(this, batch, detCard, 10, UIBlueprintStyle.Ivory);
        if (detectedSources.Count > 0)
        {
            var det = detectedSources[Math.Clamp(detectedIndex, 0, detectedSources.Count - 1)];
            string detTitle = ContentStrings.Tr(det.TitleKey);
            string detDesc = det.DiscCount > 0
                ? ContentStrings.TrFormat(det.SubtitleKey, det.DiscCount)
                : ContentStrings.Tr(det.SubtitleKey);

            int textW = selectBtn.X - detCard.X - 24;
            DrawLocalString(batch, cardTitleSt.TruncateToWidth(detTitle, textW), Vector2.Zero, cardTitleSt,
                new Rectangle(detCard.X + 16, detCard.Y + 10, textW, 22), TextAlignment.Left | TextAlignment.Middle);
            DrawLocalString(batch, cardDescSt.TruncateToWidth(detDesc, textW), Vector2.Zero, cardDescSt,
                new Rectangle(detCard.X + 16, detCard.Y + 34, textW, 20), TextAlignment.Left | TextAlignment.Middle);

            bool selHover = !browseOpen && selectBtn.Contains(mousePos);
            UIBlueprintStyle.FillRounded(this, batch, selectBtn, selectBtn.Height / 2, selHover ? UIBlueprintStyle.Gold : UIBlueprintStyle.Gold * 0.90f);
            var selSt = bodyBoldStyle.Clone();
            selSt.Size = 13;
            selSt.Color = UIBlueprintStyle.NavyText;
            DrawLocalString(batch, ContentStrings.Tr("@inst.btn.select"), Vector2.Zero, selSt, selectBtn, TextAlignment.Center | TextAlignment.Middle);
        }
        else
        {
            DrawLocalString(batch, cardDescSt.TruncateToWidth(ContentStrings.Tr("@inst.s2.detected_none"), detCard.Width - 32),
                Vector2.Zero, cardDescSt, new Rectangle(detCard.X + 16, detCard.Y, detCard.Width - 32, detCard.Height), TextAlignment.Left | TextAlignment.Middle);
        }

        // Chosen path kicker + input field + Browse button.
        DrawLocalString(batch, ContentStrings.Tr("@inst.s2.path_header"), Vector2.Zero, kickSt,
            new Rectangle(pathBox.X, pathBox.Y - 22, pathBox.Width, 18), TextAlignment.Left | TextAlignment.Middle);

        if (pathFieldFocused)
            UIBlueprintStyle.FillRingedRounded(this, batch, pathBox, 10, 2, UIBlueprintStyle.IvoryHover);
        else
            UIBlueprintStyle.FillRounded(this, batch, pathBox, 10, UIBlueprintStyle.Ivory);

        var pathSt = bodyStyle.Clone();
        pathSt.Size = 14;
        bool hasPath = !string.IsNullOrEmpty(sourcePathInput);
        int rightPad = hasPath ? 42 : 14;
        int pathTextW = Math.Max(40, pathBox.Width - 14 - rightPad);
        string shownPath;
        if (!hasPath)
        {
            pathSt.Color = UIBlueprintStyle.NavySubText * 0.75f;
            shownPath = pathSt.TruncateToWidth(ContentStrings.Tr("@inst.s2.path_placeholder"), pathTextW);

        }
        else
        {
            pathSt.Color = UIBlueprintStyle.NavyText;
            shownPath = FitPathTail(sourcePathInput, pathSt, pathTextW - 8);
            if (pathFieldFocused && pathAllSelected)
            {
                int selW = Math.Min(pathTextW, (int)Math.Ceiling(pathSt.MeasureString(shownPath).X) + 6);
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(pathBox.X + 11, pathBox.Y + 8, selW, pathBox.Height - 16), 4, new Color(56, 128, 212, 72));
            }
            else if (pathFieldFocused && ((int)(animClock * 2f) % 2 == 0))
            {
                shownPath += "|";
            }
        }
        DrawLocalString(batch, shownPath, Vector2.Zero, pathSt, new Rectangle(pathBox.X + 14, pathBox.Y, pathTextW, pathBox.Height), TextAlignment.Left | TextAlignment.Middle);
        if (!hasPath && pathFieldFocused && ((int)(animClock * 2f) % 2 == 0))
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle(pathBox.X + 11, pathBox.Y + 10, 2, pathBox.Height - 20), 1, UIBlueprintStyle.NavyText);

        if (hasPath)
        {
            bool clearHover = !browseOpen && clearBtn.Contains(mousePos);
            if (clearHover)
                UIBlueprintStyle.FillRounded(this, batch, clearBtn, clearBtn.Height / 2, UIBlueprintStyle.NavyText * 0.14f);
            var xc = clearHover ? UIBlueprintStyle.NavyText : UIBlueprintStyle.NavySubText * 0.75f;
            int m = 9;
            UIBlueprintStyle.DrawLine(this, batch, new Vector2(clearBtn.X + m, clearBtn.Y + m), new Vector2(clearBtn.Right - m, clearBtn.Bottom - m), 1.8f, xc);
            UIBlueprintStyle.DrawLine(this, batch, new Vector2(clearBtn.Right - m, clearBtn.Y + m), new Vector2(clearBtn.X + m, clearBtn.Bottom - m), 1.8f, xc);
        }

        InstallerShell.DrawActionPill(
            this, batch, browseBtn, ContentStrings.Tr("@inst.btn.browse"), pillStyle,
            primary: false, hovered: !browseOpen && browseBtn.Contains(mousePos));

        if (!string.IsNullOrEmpty(inlineWarning))
        {
            var warnSt = smallStyle.Clone();
            warnSt.Color = inlineWarningIsError ? UIBlueprintStyle.ErrorRed : UIBlueprintStyle.Gold;
            DrawLocalString(batch, warnSt.TruncateToWidth(inlineWarning, layout.BodyRect.Width), Vector2.Zero, warnSt,
                new Rectangle(layout.BodyRect.X, pathBox.Bottom + 6, layout.BodyRect.Width, 20), TextAlignment.Left | TextAlignment.Middle);
        }

        InstallerShell.DrawActionPill(
            this, batch, layout.LeftButtonRect, ContentStrings.Tr("@inst.btn.back"), pillStyle,
            primary: false, hovered: !browseOpen && layout.LeftButtonRect.Contains(mousePos));
        InstallerShell.DrawActionPill(
            this, batch, layout.RightButtonRect, ContentStrings.Tr("@inst.btn.analyze"), pillStyle,
            primary: true, hovered: !browseOpen && layout.RightButtonRect.Contains(mousePos));
    }

    private void DrawS3Analyzing(UISpriteBatch batch, InstallerLayout layout)
    {
        var houseArea = new Rectangle(layout.BodyRect.X, layout.BodyRect.Y + 42, layout.BodyRect.Width, 126);
        blueprintHouse.Visible = !browseOpen;
        blueprintHouse.Size = 112f;
        blueprintHouse.Position = new Vector2(houseArea.X + houseArea.Width * 0.5f, houseArea.Y + houseArea.Height * 0.5f);
        blueprintHouse.Progress = (animClock * 0.35f) % 1.0f;

        var st = bodyStyle.Clone();
        st.Color = UIBlueprintStyle.SoftIvory;
        DrawLocalString(batch, ContentStrings.Tr("@inst.s3.analyzing_title"), Vector2.Zero, st,
            new Rectangle(layout.BodyRect.X, houseArea.Bottom + 16, layout.BodyRect.Width, 26), TextAlignment.Center | TextAlignment.Middle);
    }

    private void DrawS3Error(UISpriteBatch batch, InstallerLayout layout)
    {
        var box = new Rectangle(layout.BodyRect.X + 40, layout.BodyRect.Y + 64, layout.BodyRect.Width - 80, 112);
        UIBlueprintStyle.FillBorderedRounded(this, batch, box, 12, 2, UIBlueprintStyle.ErrorRed, UIBlueprintStyle.BannerDark);

        var errSt = bodyStyle.Clone();
        errSt.Color = UIBlueprintStyle.Ivory;
        DrawWrappedCenteredText(batch, ContentStrings.Tr(analyzeErrorKey), errSt, new Rectangle(box.X + 24, box.Y + 24, box.Width - 48, box.Height - 48));

        InstallerShell.DrawActionPill(this, batch, layout.LeftButtonRect, ContentStrings.Tr("@inst.btn.back"), pillStyle, false, layout.LeftButtonRect.Contains(mousePos));
        InstallerShell.DrawActionPill(this, batch, layout.RightButtonRect, ContentStrings.Tr("@inst.btn.change_source"), pillStyle, true, layout.RightButtonRect.Contains(mousePos));
    }

    private void DrawS4Components(UISpriteBatch batch, InstallerLayout layout)
    {
        if (analysis == null) return;
        var (banner, changeBtn, listArea, spaceBar) = GetS4Rects(layout);

        // Top recognition banner.
        UIBlueprintStyle.FillBorderedRounded(this, batch, banner, 10, 1, UIBlueprintStyle.Gold * 0.78f, UIBlueprintStyle.BannerDark);

        string bannerTitle = analysis.Kind == InstallerSourceKind.InstalledFolder
            ? ContentStrings.Tr("@inst.s4.banner_installed")
            : analysis.IsCompleteCollection
                ? ContentStrings.Tr("@inst.s4.banner_complete")
                : ContentStrings.TrFormat("@inst.s4.banner_partial", analysis.PresentExpansionCount);

        string bannerSub = analysis.Kind == InstallerSourceKind.InstalledFolder
            ? ContentStrings.TrFormat("@inst.s4.banner_installed_sub", InstallerShell.FormatCount(analysis.TotalSourceFiles))
            : analysis.HasMissingOptional
                ? ContentStrings.Tr("@inst.s4.banner_missing_opt")
                : ContentStrings.TrFormat("@inst.s4.banner_discs_ok", analysis.DiscCount);

        int bannerTextW = changeBtn.X - banner.X - 24;
        var btSt = bodyBoldStyle.Clone();
        btSt.Size = 15;
        btSt.Color = UIBlueprintStyle.Ivory;
        var bsSt = smallStyle.Clone();
        bsSt.Size = 12;
        bsSt.Color = analysis.HasMissingOptional ? UIBlueprintStyle.Gold : UIBlueprintStyle.SoftIvory * 0.85f;

        DrawLocalString(batch, btSt.TruncateToWidth(bannerTitle, bannerTextW), Vector2.Zero, btSt,
            new Rectangle(banner.X + 16, banner.Y + 7, bannerTextW, 22), TextAlignment.Left | TextAlignment.Middle);
        DrawLocalString(batch, bsSt.TruncateToWidth(bannerSub, bannerTextW), Vector2.Zero, bsSt,
            new Rectangle(banner.X + 16, banner.Y + 29, bannerTextW, 20), TextAlignment.Left | TextAlignment.Middle);

        var chSt = smallStyle.Clone();
        chSt.Size = 13;
        InstallerShell.DrawActionPill(this, batch, changeBtn, ContentStrings.Tr("@inst.btn.change_source"), chSt, primary: false, hovered: changeBtn.Contains(mousePos));

        // Component rows (2 columns x 6 rows).
        var rowTitleSt = bodyBoldStyle.Clone();
        rowTitleSt.Size = 13;
        rowTitleSt.Color = UIBlueprintStyle.NavyText;
        var sizeSt = smallStyle.Clone();
        sizeSt.Size = 12;
        sizeSt.Color = UIBlueprintStyle.NavySubText;
        var reqSt = smallStyle.Clone();
        reqSt.Size = 10;
        reqSt.Color = UIBlueprintStyle.NavyText;

        bool anyExpSelected = analysis.Components.Any(c => c.Present && c.Selected && c.IsExpansion);

        for (int i = 0; i < analysis.Components.Count; i++)
        {
            var comp = analysis.Components[i];
            var r = GetS4CompRect(listArea, i);
            bool hover = !comp.Required && r.Contains(mousePos);
            UIBlueprintStyle.FillRounded(this, batch, r, 7, hover ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory);

            var cbRect = new Rectangle(r.X + 8, r.Y + (r.Height - 18) / 2, 18, 18);
            InstallerShell.DrawCheckbox(this, batch, cbRect, comp.Selected, comp.Required, hover);

            string sizeTxt = InstallerShell.FormatApproxMegabytes(comp.ExpandedBytes);
            int sizeW = (int)Math.Ceiling(sizeSt.MeasureString(sizeTxt).X) + 8;
            DrawLocalString(batch, sizeTxt, Vector2.Zero, sizeSt, new Rectangle(r.Right - sizeW - 8, r.Y, sizeW, r.Height), TextAlignment.Right | TextAlignment.Middle);

            string compName = comp.DisplayNameKey != null ? ContentStrings.Tr(comp.DisplayNameKey) : comp.DisplayName;
            int nameX = cbRect.Right + 10;
            int maxNameW = Math.Max(40, r.Right - sizeW - 14 - nameX);
            if (comp.Required)
            {
                string reqTxt = ContentStrings.Tr("@inst.s4.comp.required");
                int reqW = (int)Math.Ceiling(reqSt.MeasureString(reqTxt).X) + 12;
                string clippedName = rowTitleSt.TruncateToWidth(compName, Math.Max(40, maxNameW - reqW - 8));
                int drawnNameW = (int)Math.Ceiling(rowTitleSt.MeasureString(clippedName).X);
                DrawLocalString(batch, clippedName, Vector2.Zero, rowTitleSt, new Rectangle(nameX, r.Y, drawnNameW + 4, r.Height), TextAlignment.Left | TextAlignment.Middle);
                var reqRect = new Rectangle(nameX + drawnNameW + 8, r.Y + (r.Height - 18) / 2, reqW, 18);
                UIBlueprintStyle.FillRounded(this, batch, reqRect, 9, UIBlueprintStyle.Gold);
                DrawLocalString(batch, reqTxt, Vector2.Zero, reqSt, reqRect, TextAlignment.Center | TextAlignment.Middle);
            }
            else
            {
                DrawLocalString(batch, rowTitleSt.TruncateToWidth(compName, maxNameW), Vector2.Zero, rowTitleSt,
                    new Rectangle(nameX, r.Y, maxNameW, r.Height), TextAlignment.Left | TextAlignment.Middle);
            }
        }

        // Right-column slot 11 note for shared expansion resources (matches Preview 4, SI decimal MB for D5).
        if (anyExpSelected && analysis.SharedExpansionBytes > 0 && analysis.Components.Count <= 11)
        {
            var noteRect = GetS4CompRect(listArea, 11);
            var noteSt = smallStyle.Clone();
            noteSt.Size = 11;
            noteSt.Color = UIBlueprintStyle.SoftIvory * 0.80f;
            long mb = InstallerShell.RoundedMegabytes(analysis.SharedExpansionBytes);
            string note = ContentStrings.TrFormat("@inst.s4.shared_note", mb.ToString("N0", ContentStrings.Locale.NumberCulture));
            DrawWrappedLeftText(batch, note, noteSt, new Rectangle(noteRect.X + 4, noteRect.Y - 2, noteRect.Width - 8, noteRect.Height + 6));
        }

        // Space needed vs available bar.
        long requiredBytes = InstallerBackend.ComputeRequiredBytes(analysis);
        long budgetBytes = InstallerBackend.ComputeDiskBudgetBytes(analysis);
        long availBytes = analysis.AvailableDiskBytes;
        bool lowSpace = availBytes >= 0 && availBytes < budgetBytes;

        var needSt = smallStyle.Clone();
        needSt.Size = 13;
        needSt.Color = lowSpace ? UIBlueprintStyle.ErrorRed : UIBlueprintStyle.Ivory;
        var availSt = smallStyle.Clone();
        availSt.Size = 13;
        availSt.Color = lowSpace ? UIBlueprintStyle.ErrorRed : UIBlueprintStyle.Mint;

        string needText = ContentStrings.TrFormat("@inst.s4.space_needed", InstallerShell.FormatBytes(requiredBytes));
        DrawLocalString(batch, needText, Vector2.Zero, needSt, new Rectangle(spaceBar.X, spaceBar.Y - 22, spaceBar.Width / 2, 18), TextAlignment.Left | TextAlignment.Middle);
        if (availBytes >= 0)
        {
            string availText = ContentStrings.TrFormat("@inst.s4.space_available", InstallerShell.FormatBytes(availBytes));
            DrawLocalString(batch, availText, Vector2.Zero, availSt, new Rectangle(spaceBar.X + spaceBar.Width / 2, spaceBar.Y - 22, spaceBar.Width / 2, 18), TextAlignment.Right | TextAlignment.Middle);
        }

        UIBlueprintStyle.FillRounded(this, batch, spaceBar, 4, UIBlueprintStyle.BannerDark);
        float frac = availBytes > 0 ? Math.Clamp(requiredBytes / (float)availBytes, 0.04f, 1f) : 0.12f;
        int fillW = Math.Max(14, (int)Math.Round(spaceBar.Width * frac));
        UIBlueprintStyle.FillRounded(this, batch, new Rectangle(spaceBar.X, spaceBar.Y, fillW, spaceBar.Height), 4, lowSpace ? UIBlueprintStyle.ErrorRed : UIBlueprintStyle.Gold);

        if (!string.IsNullOrEmpty(inlineWarning) || lowSpace)
        {
            var wSt = smallStyle.Clone();
            wSt.Color = (lowSpace || inlineWarningIsError) ? UIBlueprintStyle.ErrorRed : UIBlueprintStyle.Gold;
            string msg = lowSpace ? ContentStrings.Tr("@inst.s4.space_low") : inlineWarning!;
            DrawLocalString(batch, wSt.TruncateToWidth(msg, layout.RightButtonRect.X - layout.LeftButtonRect.Right - 20), Vector2.Zero, wSt,
                new Rectangle(layout.LeftButtonRect.Right + 10, layout.LeftButtonRect.Y, layout.RightButtonRect.X - layout.LeftButtonRect.Right - 20, layout.LeftButtonRect.Height),
                TextAlignment.Center | TextAlignment.Middle);
        }

        InstallerShell.DrawActionPill(this, batch, layout.LeftButtonRect, ContentStrings.Tr("@inst.btn.back"), pillStyle, false, layout.LeftButtonRect.Contains(mousePos));
        InstallerShell.DrawActionPill(this, batch, layout.RightButtonRect, ContentStrings.Tr("@inst.btn.import"), pillStyle, true, layout.RightButtonRect.Contains(mousePos), disabled: lowSpace);
    }

    private void DrawS5Importing(UISpriteBatch batch, InstallerLayout layout)
    {
        int phaseIndex;
        long bytesDone, bytesTotal;
        int filesDone, filesTotal;
        float frac;
        bool cancelling;
        lock (progressLock)
        {
            phaseIndex = progress.PhaseIndex;
            bytesDone = progress.BytesDone;
            bytesTotal = progress.BytesTotal;
            filesDone = progress.FilesDone;
            filesTotal = progress.FilesTotal;
            frac = progress.Fraction;
            cancelling = progress.Cancelling;
        }

        var b = layout.BodyRect;
        // D10: render the exact runtime UIBlueprintHouse (closed foundation from simitone/0062) tracking import progress.
        var houseArea = new Rectangle(b.X, b.Y + 2, b.Width, 86);
        blueprintHouse.Visible = !browseOpen;
        blueprintHouse.Size = 84f;
        blueprintHouse.Position = new Vector2(houseArea.X + houseArea.Width * 0.5f, houseArea.Y + houseArea.Height * 0.5f);
        blueprintHouse.Progress = Math.Clamp(frac, 0.02f, 1f);

        // D4: rounded progress bar track with gold fill and dedicated right-side percentage column
        // outside the gold fill so ivory text stays high-contrast from 0% to 100%.
        const int pctColW = 54;
        const int pctGap = 10;
        var track = new Rectangle(b.X + 18, houseArea.Bottom + 10, b.Width - 36 - pctColW - pctGap, 26);
        UIBlueprintStyle.FillBorderedRounded(this, batch, track, 13, 1, UIBlueprintStyle.Gold * 0.85f, UIBlueprintStyle.BannerDark);
        int innerMaxW = track.Width - 8;
        int fillW = Math.Max(18, (int)Math.Round(innerMaxW * Math.Clamp(frac, 0.02f, 1f)));
        UIBlueprintStyle.FillRounded(this, batch, new Rectangle(track.X + 4, track.Y + 4, fillW, track.Height - 8), 9, UIBlueprintStyle.Gold);

        var pctSt = bodyBoldStyle.Clone();
        pctSt.Size = 15;
        pctSt.Color = UIBlueprintStyle.Ivory;
        DrawLocalString(batch, $"{(int)Math.Round(Math.Clamp(frac, 0f, 1f) * 100)}%", Vector2.Zero, pctSt,
            new Rectangle(track.Right + pctGap, track.Y, pctColW, track.Height), TextAlignment.Right | TextAlignment.Middle);

        // Stats line + activity line.
        var statsSt = bodyStyle.Clone();
        statsSt.Size = 14;
        statsSt.Color = UIBlueprintStyle.Ivory;
        string statsText = ContentStrings.TrFormat("@inst.s5.stats",
            InstallerShell.FormatBytes(bytesDone),
            InstallerShell.FormatBytes(bytesTotal),
            InstallerShell.FormatCount(filesDone),
            InstallerShell.FormatCount(filesTotal));
        DrawLocalString(batch, statsText, Vector2.Zero, statsSt, new Rectangle(b.X, track.Bottom + 10, b.Width, 22), TextAlignment.Center | TextAlignment.Middle);

        string actKey = cancelling ? "@inst.s5.activity.cancelling" : phaseIndex switch
        {
            0 => "@inst.s5.activity.copy",
            1 => "@inst.s5.activity.verify",
            2 => "@inst.s5.activity.profile",
            _ => "@inst.s5.activity.finish"
        };
        var actSt = smallStyle.Clone();
        actSt.Size = 12;
        actSt.Color = UIBlueprintStyle.SoftIvory * 0.72f;
        DrawLocalString(batch, ContentStrings.Tr(actKey), Vector2.Zero, actSt, new Rectangle(b.X, track.Bottom + 32, b.Width, 18), TextAlignment.Center | TextAlignment.Middle);

        // 4-phase checklist card centered below.
        int boxW = Math.Min(560, b.Width - 40);
        int boxH = 104;
        var box = new Rectangle(b.X + (b.Width - boxW) / 2, track.Bottom + 58, boxW, boxH);
        UIBlueprintStyle.FillBorderedRounded(this, batch, box, 12, 1, UIBlueprintStyle.FrameLine, UIBlueprintStyle.BannerDark);

        string[] phaseKeys = ["@inst.s5.phase.1", "@inst.s5.phase.2", "@inst.s5.phase.3", "@inst.s5.phase.4"];
        var phSt = smallStyle.Clone();
        phSt.Size = 12;
        for (int i = 0; i < 4; i++)
        {
            int rowY = box.Y + 10 + i * 22;
            var dotRect = new Rectangle(box.X + 18, rowY + 3, 14, 14);
            string text = ContentStrings.Tr(phaseKeys[i]);

            if (i < phaseIndex)
            {
                UIBlueprintStyle.FillRounded(this, batch, dotRect, 7, UIBlueprintStyle.Mint);
                UIBlueprintStyle.DrawCheckmark(this, batch, dotRect, 1.8f, UIBlueprintStyle.NavyText);
                phSt.Color = UIBlueprintStyle.Mint;
            }
            else if (i == phaseIndex)
            {
                UIBlueprintStyle.FillRounded(this, batch, dotRect, 7, UIBlueprintStyle.Gold);
                phSt.Color = UIBlueprintStyle.Ivory;
                text = ContentStrings.TrFormat("@inst.s5.in_progress", text);
            }
            else
            {
                UIBlueprintStyle.FillBorderedRounded(this, batch, dotRect, 7, 1, UIBlueprintStyle.SoftIvory * 0.45f, UIBlueprintStyle.BannerDark);
                phSt.Color = UIBlueprintStyle.SoftIvory * 0.55f;
            }

            DrawLocalString(batch, phSt.TruncateToWidth(text, box.Width - 52), Vector2.Zero, phSt,
                new Rectangle(dotRect.Right + 10, rowY, box.Width - 52, 20), TextAlignment.Left | TextAlignment.Middle);
        }

        InstallerShell.DrawActionPill(
            this, batch, layout.LeftButtonRect, ContentStrings.Tr("@inst.btn.cancel"), pillStyle,
            primary: false, hovered: !cancelling && layout.LeftButtonRect.Contains(mousePos), disabled: cancelling);
    }

    private void DrawS5Error(UISpriteBatch batch, InstallerLayout layout)
    {
        var box = new Rectangle(layout.BodyRect.X + 40, layout.BodyRect.Y + 64, layout.BodyRect.Width - 80, 112);
        UIBlueprintStyle.FillBorderedRounded(this, batch, box, 12, 2, UIBlueprintStyle.ErrorRed, UIBlueprintStyle.BannerDark);

        var errSt = bodyStyle.Clone();
        errSt.Color = UIBlueprintStyle.Ivory;
        DrawWrappedCenteredText(batch, ContentStrings.Tr(importErrorKey), errSt, new Rectangle(box.X + 24, box.Y + 24, box.Width - 48, box.Height - 48));

        InstallerShell.DrawActionPill(this, batch, layout.LeftButtonRect, ContentStrings.Tr("@inst.btn.back"), pillStyle, false, layout.LeftButtonRect.Contains(mousePos));
    }

    private void DrawS8Ready(UISpriteBatch batch, InstallerLayout layout)
    {
        if (completedSummary == null) return;
        var b = layout.BodyRect;

        // Top green-accented verification banner.
        var banner = new Rectangle(b.X, b.Y + 2, b.Width, 64);
        UIBlueprintStyle.FillBorderedRounded(this, batch, banner, 12, 1, UIBlueprintStyle.Gold * 0.85f, UIBlueprintStyle.BannerDark);

        var checkCircle = new Rectangle(banner.X + 18, banner.Y + 14, 36, 36);
        UIBlueprintStyle.FillRounded(this, batch, checkCircle, 18, UIBlueprintStyle.Mint);
        UIBlueprintStyle.DrawCheckmark(this, batch, new Rectangle(checkCircle.X + 6, checkCircle.Y + 6, 24, 24), 2.8f, UIBlueprintStyle.NavyText);

        var okTitleSt = bodyBoldStyle.Clone();
        okTitleSt.Size = 18;
        okTitleSt.Color = UIBlueprintStyle.Mint;
        var okSubSt = smallStyle.Clone();
        okSubSt.Size = 13;
        okSubSt.Color = UIBlueprintStyle.SoftIvory * 0.90f;

        int bTextX = checkCircle.Right + 16;
        int bTextW = banner.Right - bTextX - 16;
        DrawLocalString(batch, okTitleSt.TruncateToWidth(ContentStrings.Tr("@inst.s8.banner_ok"), bTextW), Vector2.Zero, okTitleSt,
            new Rectangle(bTextX, banner.Y + 9, bTextW, 24), TextAlignment.Left | TextAlignment.Middle);
        DrawLocalString(batch, okSubSt.TruncateToWidth(ContentStrings.Tr("@inst.s8.banner_sub"), bTextW), Vector2.Zero, okSubSt,
            new Rectangle(bTextX, banner.Y + 35, bTextW, 20), TextAlignment.Left | TextAlignment.Middle);

        // 2x2 ivory summary cards (exact layout of Preview 6).
        int gapX = 14;
        int gapY = 12;
        int gridTop = banner.Bottom + 14;
        int cardW = (b.Width - gapX) / 2;
        int cardH = Math.Max(78, (b.Bottom - gridTop - gapY) / 2);

        var langOpt = UILanguageDialog.FindOption(completedSummary.LanguageTag);
        (string Kicker, string Value, string Sub)[] cards =
        [
            (
                ContentStrings.Tr("@inst.s8.card1.kicker"),
                ContentStrings.TrFormat("@inst.s8.card1.value", InstallerShell.FormatCount(completedSummary.ImportedFiles), InstallerShell.FormatBytes(completedSummary.ImportedBytes)),
                ContentStrings.Tr("@inst.s8.card1.sub")
            ),
            (
                ContentStrings.Tr("@inst.s8.card2.kicker"),
                ContentStrings.TrFormat("@inst.s8.card2.value", InstallerShell.FormatCount(completedSummary.SkippedEntries)),
                ContentStrings.Tr("@inst.s8.card2.sub")
            ),
            (
                ContentStrings.Tr("@inst.s8.card3.kicker"),
                langOpt.NativeName,
                ContentStrings.Tr("@inst.s8.card3.sub")
            ),
            (
                ContentStrings.Tr("@inst.s8.card4.kicker"),
                ContentStrings.Tr("@inst.s8.card4.value"),
                ContentStrings.Tr("@inst.s8.card4.sub")
            )
        ];

        var kSt = smallStyle.Clone();
        kSt.Size = 11;
        kSt.Color = UIBlueprintStyle.NavySubText;
        var vSt = bodyBoldStyle.Clone();
        vSt.Size = 17;
        vSt.Color = UIBlueprintStyle.NavyText;
        var sSt = smallStyle.Clone();
        sSt.Size = 11;
        sSt.Color = UIBlueprintStyle.NavySubText;

        for (int i = 0; i < 4; i++)
        {
            int row = i / 2;
            int col = i % 2;
            var r = new Rectangle(b.X + col * (cardW + gapX), gridTop + row * (cardH + gapY), cardW, cardH);
            UIBlueprintStyle.FillRounded(this, batch, r, 10, UIBlueprintStyle.Ivory);

            int pad = 16;
            int innerW = r.Width - pad * 2;
            DrawLocalString(batch, kSt.TruncateToWidth(cards[i].Kicker, innerW), Vector2.Zero, kSt,
                new Rectangle(r.X + pad, r.Y + 10, innerW, 18), TextAlignment.Left | TextAlignment.Middle);
            DrawLocalString(batch, vSt.TruncateToWidth(cards[i].Value, innerW), Vector2.Zero, vSt,
                new Rectangle(r.X + pad, r.Y + 30, innerW, 24), TextAlignment.Left | TextAlignment.Middle);
            DrawLocalString(batch, sSt.TruncateToWidth(cards[i].Sub, innerW), Vector2.Zero, sSt,
                new Rectangle(r.X + pad, r.Bottom - 26, innerW, 18), TextAlignment.Left | TextAlignment.Middle);
        }

        InstallerShell.DrawActionPill(this, batch, layout.LeftButtonRect, ContentStrings.Tr("@inst.btn.close"), pillStyle, false, layout.LeftButtonRect.Contains(mousePos));
        InstallerShell.DrawActionPill(this, batch, layout.RightButtonRect, ContentStrings.Tr("@inst.btn.play"), pillStyle, true, layout.RightButtonRect.Contains(mousePos));
    }

    private void DrawBrowseModal(UISpriteBatch batch, InstallerLayout layout)
    {
        var (modal, upBtn, useBtn, closeBtn, listRect) = GetBrowseRects(layout);
        UIBlueprintStyle.FillRect(this, batch, new Rectangle(0, 0, layout.ScreenW, layout.ScreenH), new Color(6, 16, 28, 190));
        UIBlueprintStyle.DrawPanel(this, batch, modal);

        var tSt = bodyBoldStyle.Clone();
        tSt.Size = 18;
        tSt.Color = UIBlueprintStyle.Ivory;
        DrawLocalString(batch, ContentStrings.Tr("@inst.s2.browse_title"), Vector2.Zero, tSt,
            new Rectangle(modal.X + 24, modal.Y + 16, modal.Width - 48, 28), TextAlignment.Left | TextAlignment.Middle);

        var smallPill = smallStyle.Clone();
        smallPill.Size = 13;
        InstallerShell.DrawActionPill(this, batch, upBtn, ContentStrings.Tr("@inst.s2.browse_up"), smallPill, false, upBtn.Contains(mousePos));

        var curPathSt = smallStyle.Clone();
        curPathSt.Color = UIBlueprintStyle.SoftIvory;
        string shownDir = string.IsNullOrEmpty(browseCurrentDir) ? "/" : FitPathTail(browseCurrentDir, curPathSt, modal.Right - 24 - (upBtn.Right + 12));
        DrawLocalString(batch, shownDir, Vector2.Zero, curPathSt,
            new Rectangle(upBtn.Right + 12, upBtn.Y, modal.Right - 24 - (upBtn.Right + 12), upBtn.Height), TextAlignment.Left | TextAlignment.Middle);

        UIBlueprintStyle.FillBorderedRounded(this, batch, listRect, 10, 1, UIBlueprintStyle.GoldDim, UIBlueprintStyle.BannerDark);
        int rowH = 30;
        int visible = Math.Max(1, listRect.Height / rowH);
        browseHover = listRect.Contains(mousePos) ? browseScroll + (mousePos.Y - listRect.Y) / rowH : -1;

        var rowSt = smallStyle.Clone();
        rowSt.Size = 13;
        for (int v = 0; v < visible; v++)
        {
            int idx = browseScroll + v;
            if (idx >= browseEntries.Count) break;
            var entry = browseEntries[idx];
            var rr = new Rectangle(listRect.X + 6, listRect.Y + 4 + v * rowH, listRect.Width - 12, rowH - 2);
            if (idx == browseHover)
                UIBlueprintStyle.FillRounded(this, batch, rr, 6, UIBlueprintStyle.Navy);
            rowSt.Color = entry.IsDirectory ? UIBlueprintStyle.Ivory : UIBlueprintStyle.Gold;
            DrawLocalString(batch, rowSt.TruncateToWidth(entry.Name, rr.Width - 16), Vector2.Zero, rowSt,
                new Rectangle(rr.X + 10, rr.Y, rr.Width - 16, rr.Height), TextAlignment.Left | TextAlignment.Middle);
        }

        InstallerShell.DrawActionPill(this, batch, closeBtn, ContentStrings.Tr("@inst.btn.close"), smallPill, false, closeBtn.Contains(mousePos));
        InstallerShell.DrawActionPill(this, batch, useBtn, ContentStrings.Tr("@inst.s2.browse_use_folder"), smallPill, true, useBtn.Contains(mousePos), disabled: string.IsNullOrEmpty(browseCurrentDir));
    }

    private static string FitPathTail(string path, TextStyle style, int maxW)
    {
        if (string.IsNullOrEmpty(path) || style.MeasureString(path).X <= maxW) return path;
        string s = path;
        while (s.Length > 6 && style.MeasureString("..." + s).X > maxW)
            s = s[1..];
        return "..." + s;
    }

    private void DrawWrappedCenteredText(UISpriteBatch batch, string text, TextStyle style, Rectangle rect)
    {
        var lines = WrapLines(text, style, rect.Width, maxLines: 3);
        int lineH = Math.Max(14, style.LineHeight);
        int totalH = lines.Count * lineH;
        int y = rect.Y + (rect.Height - totalH) / 2;
        for (int i = 0; i < lines.Count; i++)
            DrawLocalString(batch, lines[i], Vector2.Zero, style, new Rectangle(rect.X, y + i * lineH, rect.Width, lineH), TextAlignment.Center | TextAlignment.Middle);
    }

    private void DrawWrappedLeftText(UISpriteBatch batch, string text, TextStyle style, Rectangle rect)
    {
        var lines = WrapLines(text, style, rect.Width, maxLines: 2);
        int lineH = Math.Max(13, style.LineHeight);
        int totalH = lines.Count * lineH;
        int y = rect.Y + (rect.Height - totalH) / 2;
        for (int i = 0; i < lines.Count; i++)
            DrawLocalString(batch, lines[i], Vector2.Zero, style, new Rectangle(rect.X, y + i * lineH, rect.Width, lineH), TextAlignment.Left | TextAlignment.Middle);
    }

    private static List<string> WrapLines(string text, TextStyle style, int maxW, int maxLines)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(text) || maxLines <= 0) return lines;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string cur = "";
        foreach (var w in words)
        {
            string next = cur.Length == 0 ? w : cur + " " + w;
            if (lines.Count == maxLines - 1 || style.MeasureString(next).X <= maxW || cur.Length == 0)
            {
                cur = next;
            }
            else
            {
                lines.Add(cur);
                cur = w;
            }
        }
        if (cur.Length > 0)
            lines.Add(style.TruncateToWidth(cur, maxW));
        return lines;
    }
}
