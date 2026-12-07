using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.Content;
using FSO.LotView.Components;
using FSO.SimAntics;
using FSO.SimAntics.Primitives;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Simitone.Client.UI.Panels
{
    /// <summary>
    /// Dayframe ADR-017: subtle bottom-right Picture-in-Picture notification card driven by
    /// TS1 Special Effect (primitive 35) via <see cref="VM.OnTS1SpecialEffect"/>.
    /// </summary>
    public class UITS1PipPanel : UIContainer
    {
        private const float MaxOpacity = 0.94f;
        private const float DefaultDismissMs = 6000f;
        private const int MinDismissMs = 1500;
        private const int MaxDismissMs = 30000;
        private const float MarginRight = 16f;
        private const float MarginBottomClosed = 16f;
        private const float MarginBottomPanelOpen = 155f; // clears UIMainPanel (Y = ScreenHeight - 143, H = 128) + 12px gap

        private readonly TS1GameScreen Game;
        private VM SubscribedVM;

        private UIImage Frame;
        private UILabel HeaderLabel;
        private UILabel CaptionLabel;
        private UITwoStateButton CloseBtn;
        private Texture2D RulePx;
        private UIMouseEventRef ClickEvt;

        private Texture2D PreviewTex;
        private bool PreviewDisposable;
        private Rectangle PreviewRect;

        private Stopwatch DismissWatch = new Stopwatch();
        private bool LastPanelActive;
        private int LastScreenW;
        private int LastScreenH;

        public bool PipActive { get; private set; }
        public VMEntity TargetEntity { get; private set; }
        public string CurrentTitle { get; private set; } = "";
        public string CurrentCaption { get; private set; } = "";
        public float DismissRemainingSec { get; private set; }
        public Vector2 PanelSize { get; private set; } = new Vector2(220, 181);

        public UITS1PipPanel(TS1GameScreen screen) : base()
        {
            Game = screen;
            var ui = Content.Get().CustomUI;
            var gd = GameFacade.GraphicsDevice;

            // DF-UI-08 (0058): navy card with a gold ring (nine slices of 18).
            Frame = new UIImage(ui.Get("df_pip_frame.png").Get(gd)).With9Slice(18, 18, 18, 18);
            RulePx = TextureGenerator.GetPxWhite(gd);
            Add(Frame);

            HeaderLabel = new UILabel();
            HeaderLabel.CaptionStyle = HeaderLabel.CaptionStyle.Clone();
            HeaderLabel.CaptionStyle.Size = 11;
            HeaderLabel.CaptionStyle.Color = UIBlueprintStyle.Gold;
            HeaderLabel.Alignment = TextAlignment.Left | TextAlignment.Middle;
            Add(HeaderLabel);

            CaptionLabel = new UILabel();
            CaptionLabel.CaptionStyle = CaptionLabel.CaptionStyle.Clone();
            CaptionLabel.CaptionStyle.Size = 11;
            CaptionLabel.CaptionStyle.Color = UIBlueprintStyle.Ivory;
            CaptionLabel.Alignment = TextAlignment.Center | TextAlignment.Top;
            CaptionLabel.Wrapped = true;
            // DF-UI-08 (0058): the card is sized for three caption lines; a longer caption is cut instead of running out of the frame.
            CaptionLabel.MaxLines = 3;
            Add(CaptionLabel);

            // Two-frame 24x24 art (not tinted); the click area is 36x36, centred on the X.
            CloseBtn = new UITwoStateButton(ui.Get("df_pip_close.png").Get(gd));
            CloseBtn.InflateHitbox(6, 6);
            CloseBtn.OnButtonClick += (b) => HidePip();
            Add(CloseBtn);

            ClickEvt = ListenForMouse(new Rectangle(0, 0, (int)PanelSize.X, (int)PanelSize.Y), OnMouseEvent);

            Opacity = 0f;
            Visible = false;
            ApplyPanelSize(PanelSize);
            UpdateLayout();

            SubscribedVM = Game.vm;
            if (SubscribedVM != null)
                SubscribedVM.OnTS1SpecialEffect += HandleSpecialEffect;
        }

        private void OnMouseEvent(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseUp && PipActive)
            {
                CenterCameraOnTarget();
            }
        }

        public void CenterCameraOnTarget()
        {
            var target = TargetEntity;
            if (target == null || target.Dead || target.WorldUI == null) return;
            Game.vm?.Context?.World?.CenterTo(target.WorldUI);
        }

        public void HandleSpecialEffect(VMSpecialEffectEvent evt)
        {
            if (evt.IsCameraCenter) return;
            if (evt.PiPShow) ShowEvent(evt);
            else if (evt.PiPHide) HidePip();
        }

        public void ShowEvent(VMSpecialEffectEvent evt)
        {
            TargetEntity = evt.StackObject;
            var size = ResolvePanelSize(evt.SizePx);
            ApplyPanelSize(size);

            ReleasePreview();
            PreviewTex = CapturePreview(evt.StackObject, out PreviewDisposable);

            CurrentTitle = ResolveTitle(evt.StackObject);
            CurrentCaption = (evt.Caption ?? "").Trim();
            HeaderLabel.Caption = HeaderLabel.CaptionStyle.TruncateToWidth(CurrentTitle, (int)(PanelSize.X - 42));
            CaptionLabel.Caption = CurrentCaption;

            int timeoutMs = evt.TimeoutMs > 0
                ? Math.Max(MinDismissMs, Math.Min(MaxDismissMs, evt.TimeoutMs))
                : (int)DefaultDismissMs;
            DismissRemainingSec = timeoutMs / 1000f;
            DismissWatch.Restart();

            PipActive = true;
            Visible = true;
            UpdateLayout();
            GameFacade.Screens.Tween.To(this, 0.25f, new Dictionary<string, float>() { { "Opacity", MaxOpacity } }, TweenQuad.EaseOut);
        }

        public void HidePip()
        {
            if (!PipActive && Opacity <= 0.01f) return;
            PipActive = false;
            DismissRemainingSec = 0f;
            DismissWatch.Stop();
            GameFacade.Screens.Tween.To(this, 0.25f, new Dictionary<string, float>() { { "Opacity", 0f } }, TweenQuad.EaseOut);
        }

        private static Vector2 ResolvePanelSize(int sizePx)
        {
            // DF-UI-08 (0058): +29 px for a three-line caption (3 x 19 px) inside the card.
            if (sizePx <= 100) return new Vector2(188, 165);
            if (sizePx <= 200) return new Vector2(220, 181);
            return new Vector2(252, 201);
        }

        private static string ResolveTitle(VMEntity entity)
        {
            if (entity != null && !string.IsNullOrWhiteSpace(entity.Name))
                return entity.Name;
            return FSO.Client.GameContent.ContentStrings.LocalizeUI("Event", "Evento");
        }

        private Texture2D CapturePreview(VMEntity entity, out bool disposable)
        {
            disposable = false;
            if (entity == null || entity.Dead) return null;
            var gd = GameFacade.GraphicsDevice;
            if (gd == null) return null;

            try
            {
                if (entity is VMAvatar)
                {
                    return UIIconCache.GetObject(entity);
                }
                if (entity is VMGameObject && entity.MultitileGroup != null && Game.vm?.Context?.World != null)
                {
                    var objects = entity.MultitileGroup.Objects;
                    if (objects != null && objects.Count > 0)
                    {
                        var comps = new ObjectComponent[objects.Count];
                        bool allValid = true;
                        for (int i = 0; i < objects.Count; i++)
                        {
                            var comp = objects[i].WorldUI as ObjectComponent;
                            if (comp == null) { allValid = false; break; }
                            comps[i] = comp;
                        }
                        if (allValid)
                        {
                            var thumb = Game.vm.Context.World.GetObjectThumb(comps, entity.MultitileGroup.GetBasePositions(), gd);
                            if (thumb != null && thumb.Width >= 4 && thumb.Height >= 4)
                            {
                                disposable = true;
                                return thumb;
                            }
                            thumb?.Dispose();
                        }
                    }
                    return UIIconCache.GetObject(entity) ?? UIIconCache.GetFallbackInteractionIcon();
                }
            }
            catch
            {
                // Keep PiP resilient if an entity thumbnail cannot be generated.
            }
            return null;
        }

        private void ApplyPanelSize(Vector2 size)
        {
            PanelSize = size;
            Frame.SetSize(size.X, size.Y);

            HeaderLabel.Position = new Vector2(12, 6);
            HeaderLabel.Size = new Vector2(size.X - 42, 18);

            CloseBtn.Position = new Vector2(size.X - 30, 3);

            int captionHeight = 57; // three lines of 19 px
            CaptionLabel.Position = new Vector2(10, size.Y - captionHeight - 10);
            CaptionLabel.Size = new Vector2(size.X - 20, captionHeight);

            PreviewRect = new Rectangle(12, 30, (int)size.X - 24, (int)size.Y - 30 - 6 - captionHeight - 10);

            if (ClickEvt != null)
            {
                ClickEvt.Region = new Rectangle(0, 28, (int)size.X, (int)size.Y - 28);
            }
        }

        public void UpdateLayout()
        {
            if (Game == null) return;
            bool panelOpen = Game.Frontend?.MainPanel != null && Game.Frontend.MainPanel.PanelActive;
            LastPanelActive = panelOpen;
            LastScreenW = Game.UiWidth;
            LastScreenH = Game.UiHeight;

            float bottom = panelOpen ? (Game.UiHeight - MarginBottomPanelOpen) : (Game.UiHeight - MarginBottomClosed);
            X = Game.UiWidth - PanelSize.X - MarginRight;
            Y = Math.Max(16f, bottom - PanelSize.Y);
        }

        public override void GameResized()
        {
            base.GameResized();
            UpdateLayout();
        }

        public override void Update(UpdateState state)
        {
            bool panelOpen = Game.Frontend?.MainPanel != null && Game.Frontend.MainPanel.PanelActive;
            if (panelOpen != LastPanelActive || Game.UiWidth != LastScreenW || Game.UiHeight != LastScreenH)
            {
                UpdateLayout();
            }

            if (PipActive && DismissWatch.IsRunning)
            {
                float dt = (float)DismissWatch.Elapsed.TotalSeconds;
                DismissWatch.Restart();
                DismissRemainingSec -= Math.Min(0.25f, dt);
                if (DismissRemainingSec <= 0f)
                {
                    HidePip();
                }
            }

            Visible = PipActive || Opacity > 0.01f;
            if (!Visible && PreviewTex != null && PreviewDisposable)
            {
                ReleasePreview();
            }

            base.Update(state);
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            base.Draw(batch);

            // 1 px gold rule under the header (same alpha as the quick-cheat rule of the cheat menu). DrawLocalTexture already applies the
            // panel opacity, so it fades with the frame.
            if (RulePx != null && !RulePx.IsDisposed)
                DrawLocalTexture(batch, RulePx, null, new Vector2(12, 27), new Vector2(PanelSize.X - 24, 1), UIBlueprintStyle.Gold * (178f / 255f));

            if (PreviewTex != null && !PreviewTex.IsDisposed && PreviewRect.Width > 0 && PreviewRect.Height > 0)
            {
                float scale = Math.Min((float)PreviewRect.Width / PreviewTex.Width, (float)PreviewRect.Height / PreviewTex.Height);
                scale = Math.Min(scale, 1.35f);
                float drawW = PreviewTex.Width * scale;
                float drawH = PreviewTex.Height * scale;
                var pos = new Vector2(
                    PreviewRect.X + (PreviewRect.Width - drawW) / 2f,
                    PreviewRect.Y + (PreviewRect.Height - drawH) / 2f);
                DrawLocalTexture(batch, PreviewTex, null, pos, new Vector2(scale), Color.White * Opacity);
            }
        }

        private void ReleasePreview()
        {
            if (PreviewTex != null && PreviewDisposable && !PreviewTex.IsDisposed)
            {
                PreviewTex.Dispose();
            }
            PreviewTex = null;
            PreviewDisposable = false;
        }

        public override void Removed()
        {
            if (SubscribedVM != null)
            {
                SubscribedVM.OnTS1SpecialEffect -= HandleSpecialEffect;
                SubscribedVM = null;
            }
            ReleasePreview();
            base.Removed();
        }
    }
}
