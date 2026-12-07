using System.Buffers.Binary;
using System.Text;
using FSO.Common.Rendering.Framework;
using FSO.Common.Rendering.Framework.Model;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using RuntimeLab.Storage;

namespace RuntimeLab.UI;

public static class SyntheticIffVerifier
{
    public static byte[] CreateRoomParameters()
    {
        var data = new byte[146];
        Encoding.ASCII.GetBytes("IFF FILE 2.5:TYPE FOLLOWED BY SIZE JAMIE DOORNBOS & MAXIS 1").CopyTo(data, 0);
        Encoding.ASCII.GetBytes("BCON").CopyTo(data, 64);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(68), 82);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(72), 4096);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(74), 16);
        Encoding.ASCII.GetBytes("Synthetic room dimensions").CopyTo(data, 76);
        data[140] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(142), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(144), 6);
        return data;
    }

    public static ushort[] ReadRoomParameters(IReadOnlyContentStore? store = null, string? fixturePath = null)
    {
        using var stream = fixturePath == null
            ? new MemoryStream(CreateRoomParameters(), writable: false)
            : (store ?? throw new ArgumentException("A fixture path requires a mounted store.")).OpenRead(fixturePath);
        var iff = new IffFile();
        iff.MarkThrowaway();
        iff.Read(stream);
        var result = iff.Get<BCON>(4096).Constants;
        if (!result.SequenceEqual(new ushort[] { 8, 6 }))
            throw new InvalidDataException("Synthetic BCON decode failed.");
        return result;
    }
}

public sealed class DayframeSyntheticLayer : IGraphicsLayer, IDisposable
{
    private readonly int columns;
    private readonly int rows;
    private GraphicsDevice device = null!;
    private SpriteBatch batch = null!;
    private Texture2D pixel = null!;
    private BasicEffect effect = null!;
    private VertexPositionColor[] geometry = [];
    private VertexPositionColor[] squareMarker = [];
    private Vector2 appliedPan;
    private float appliedZoom = 1f;
    private int width;
    private int height;
    private bool dirty = true;

    public UiThemeTokens Theme { get; }
    public SyntheticSceneCommandAdapter Commands { get; }
    public DayframeMobileHud Hud { get; }
    public TouchGestureController TouchController { get; }
    public bool AcceptInput { get; set; }
    public bool Focused { get; set; }
    public string StatusSubtitle { get; set; } = "TOUCH READY";
    public double AnimationTime { get; private set; }

    public bool Paused
    {
        get => Commands.SimulationSpeed == 0;
        set => Commands.SetSpeed(value ? 0 : Math.Max(1, Commands.SimulationSpeed));
    }

    public DayframeSyntheticLayer(int columns, int rows, UiThemeKind themeKind = UiThemeKind.Mobile)
    {
        this.columns = columns;
        this.rows = rows;
        Theme = UiThemeRegistry.Resolve(themeKind);
        UiThemeRegistry.ApplyToSimitoneStyle(Theme);
        Commands = new SyntheticSceneCommandAdapter();
        Hud = new DayframeMobileHud(Theme, Commands);
        TouchController = new TouchGestureController(Theme);
    }

    public void Initialize(GraphicsDevice graphics)
    {
        device = graphics;
        batch = new SpriteBatch(graphics);
        pixel = new Texture2D(graphics, 1, 1);
        pixel.SetData([Color.White]);
        effect = new BasicEffect(graphics)
        {
            VertexColorEnabled = true,
            View = Matrix.Identity
        };
    }

    public void Update(UpdateState state)
    {
        if (width != device.Viewport.Width || height != device.Viewport.Height)
        {
            width = device.Viewport.Width;
            height = device.Viewport.Height;
            Hud.UpdateLayout(width, height);
            dirty = true;
        }

        if (AcceptInput)
        {
            if (state.NewKeys.Contains(Keys.Space)) Paused = !Paused;
            if (state.NewKeys.Contains(Keys.R)) Commands.ResetCamera();
            TouchController.UpdateFromHardware(
                state.Time.ElapsedGameTime.TotalMilliseconds,
                allowMouseFallback: true,
                Hud.TryConsumeTap,
                Hud.IsPointOverHud,
                Commands);
        }
        else
        {
            TouchController.Reset();
        }

        if (appliedPan != Commands.CameraPan || Math.Abs(appliedZoom - Commands.CameraZoom) > 0.0001f)
        {
            appliedPan = Commands.CameraPan;
            appliedZoom = Commands.CameraZoom;
            dirty = true;
        }

        if (!Paused && Focused)
        {
            var speedMult = Commands.SimulationSpeed switch
            {
                0 => 0.0,
                1 => 1.0,
                2 => 2.0,
                _ => 3.0
            };
            AnimationTime += state.Time.ElapsedGameTime.TotalSeconds * speedMult;
        }

        if (dirty) BuildGeometry();
    }

    private Vector2 Iso(float x, float y, float z = 0)
    {
        var scale = Math.Min(width / 1100f, height / 720f) * appliedZoom;
        return new Vector2(width * 0.52f, height * 0.36f) + appliedPan + new Vector2((x - y) * 34f, (x + y) * 17f - z) * scale;
    }

    private void BuildGeometry()
    {
        var list = new List<VertexPositionColor>();
        void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color)
        {
            list.Add(new(new Vector3(a, 0), color));
            list.Add(new(new Vector3(b, 0), color));
            list.Add(new(new Vector3(c, 0), color));
            list.Add(new(new Vector3(a, 0), color));
            list.Add(new(new Vector3(c, 0), color));
            list.Add(new(new Vector3(d, 0), color));
        }

        // Back walls, checkerboard floor, and geometric furniture
        Quad(Iso(0, 0, 72), Iso(columns, 0, 72), Iso(columns, 0), Iso(0, 0), new Color(98, 127, 143));
        Quad(Iso(0, 0, 72), Iso(0, 0), Iso(0, rows), Iso(0, rows, 72), new Color(65, 89, 111));
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < columns; x++)
            {
                Quad(Iso(x + 0.025f, y + 0.025f), Iso(x + 0.975f, y + 0.025f), Iso(x + 0.975f, y + 0.975f), Iso(x + 0.025f, y + 0.975f),
                    (x + y) % 2 == 0 ? new Color(216, 210, 186) : new Color(196, 190, 165));
            }
        }

        void Box(float x, float y, float w, float d, float h, Color top, Color left, Color right)
        {
            Quad(Iso(x, y + d, h), Iso(x + w, y + d, h), Iso(x + w, y + d), Iso(x, y + d), left);
            Quad(Iso(x + w, y, h), Iso(x + w, y + d, h), Iso(x + w, y + d), Iso(x + w, y), right);
            Quad(Iso(x, y, h), Iso(x + w, y, h), Iso(x + w, y + d, h), Iso(x, y + d, h), top);
        }

        Box(1f, 0.5f, 2f, 1f, 25f, new Color(104, 195, 166), new Color(51, 115, 109), new Color(66, 145, 127));
        Box(5f, 0.6f, 1.4f, 1.4f, 31f, new Color(234, 174, 91), new Color(156, 97, 54), new Color(183, 123, 64));
        Box(3f, 3f, 1.6f, 0.9f, 17f, new Color(223, 234, 227), new Color(133, 168, 160), new Color(162, 190, 178));
        geometry = list.ToArray();

        // Upright square frame indicator (axis-aligned square, never a rotated diamond/plumbob)
        list.Clear();
        var center = Iso(4.6f, 3.9f, 40f);
        Quad(center + new Vector2(-12f, -12f), center + new Vector2(12f, -12f), center + new Vector2(12f, 12f), center + new Vector2(-12f, 12f), Theme.QuietTeal);
        Quad(center + new Vector2(6f, -16f), center + new Vector2(16f, -16f), center + new Vector2(16f, -6f), center + new Vector2(6f, -6f), Theme.SunAmber);
        squareMarker = list.ToArray();

        effect.Projection = Matrix.CreateOrthographicOffCenter(0, width, height, 0, 0, 1);
        dirty = false;
    }

    public void PreDraw(GraphicsDevice graphics) { }

    public void Draw(GraphicsDevice graphics)
    {
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.None;
        graphics.RasterizerState = RasterizerState.CullNone;
        effect.World = Matrix.Identity;
        foreach (var pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            graphics.DrawUserPrimitives(PrimitiveType.TriangleList, geometry, 0, geometry.Length / 3);
        }

        effect.World = Matrix.CreateTranslation(0, (float)Math.Sin(AnimationTime * 2.0) * 4f, 0);
        foreach (var pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            graphics.DrawUserPrimitives(PrimitiveType.TriangleList, squareMarker, 0, squareMarker.Length / 3);
        }

        batch.Begin(samplerState: SamplerState.PointClamp, blendState: BlendState.AlphaBlend);
        Hud.Draw(batch, pixel, width, height, Paused ? "PAUSED" : StatusSubtitle);
        batch.End();
    }

    public void Dispose()
    {
        effect?.Dispose();
        pixel?.Dispose();
        batch?.Dispose();
    }
}
