// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     The draws made with one drawing state: the state captured when the bucket was created, the draw
///     counts and order, the rectangle drawn and statistics of the vertices.
/// </summary>
internal sealed class GsMaterialTally
{
    private readonly ulong _prim;
    private readonly int _contextIndex;
    private readonly ulong _tex0;
    private readonly ulong _tex1;
    private readonly ulong _clamp;
    private readonly ulong _alpha;
    private readonly ulong _test;
    private readonly ulong _zbuf;
    private readonly ulong _scissor;
    private readonly GsScissorRect _scissorRect;
    private readonly ulong _fba;
    private readonly ulong _texa;
    private readonly ulong _fogCol;
    private readonly ulong _dthe;
    private readonly GsFrameTarget _target;
    private readonly string _framebufferKey;
    private readonly string _primitive;

    private long _vertices;
    private double _minR;
    private double _maxR;
    private long _sumR;
    private double _minG;
    private double _maxG;
    private long _sumG;
    private double _minB;
    private double _maxB;
    private long _sumB;
    private double _minA;
    private double _maxA;
    private long _sumA;
    private double _minU;
    private double _maxU;
    private double _minV;
    private double _maxV;
    private double _minQ;
    private double _maxQ;

    /// <summary>Captures the drawing state of a new bucket.</summary>
    public GsMaterialTally(
        string key,
        string primitive,
        ulong prim,
        int contextIndex,
        GsDrawingContext context,
        ulong texa,
        ulong fogCol,
        ulong dthe,
        GsFrameTarget target,
        string framebufferKey,
        GsScissorRect scissorRect)
    {
        Key = key;
        _primitive = primitive;
        _prim = prim;
        _contextIndex = contextIndex;
        _tex0 = context.Tex0;
        _tex1 = context.Tex1;
        _clamp = context.Clamp;
        _alpha = context.Alpha;
        _test = context.Test;
        _zbuf = context.Zbuf;
        _scissor = context.Scissor;
        _scissorRect = scissorRect;
        _fba = context.Fba;
        _texa = texa;
        _fogCol = fogCol;
        _dthe = dthe;
        _target = target;
        _framebufferKey = framebufferKey;
    }

    /// <summary>The material key the bucket is filed under.</summary>
    public string Key { get; }

    /// <summary>The pixels the bucket's draws wrote; the rasterizer adds to it.</summary>
    public long PixelsWritten { get; set; }

    /// <summary>The draws counted.</summary>
    public long Draws { get; set; }

    /// <summary>The draws whose texture was missing.</summary>
    public long MissingTextureDraws { get; set; }

    /// <summary>The draw sequence number of the first draw, or -1 before it.</summary>
    public long FirstDrawIndex { get; set; } = -1;

    /// <summary>The draw sequence number of the latest draw, or -1 before the first.</summary>
    public long LastDrawIndex { get; set; } = -1;

    /// <summary>The union of the draws' rectangles; its tally stays 0.</summary>
    public GsPixelBounds? Bounds { get; set; }

    /// <summary>Adds a vertex to the colour and texture-coordinate statistics.</summary>
    public void AddVertex(in GsVertex vertex)
    {
        if (_vertices == 0)
        {
            _minR = _maxR = vertex.R;
            _minG = _maxG = vertex.G;
            _minB = _maxB = vertex.B;
            _minA = _maxA = vertex.A;
            _minU = _maxU = vertex.U;
            _minV = _maxV = vertex.V;
            _minQ = _maxQ = vertex.Q;
        }
        else
        {
            _minR = Math.Min(_minR, vertex.R);
            _maxR = Math.Max(_maxR, vertex.R);
            _minG = Math.Min(_minG, vertex.G);
            _maxG = Math.Max(_maxG, vertex.G);
            _minB = Math.Min(_minB, vertex.B);
            _maxB = Math.Max(_maxB, vertex.B);
            _minA = Math.Min(_minA, vertex.A);
            _maxA = Math.Max(_maxA, vertex.A);
            _minU = Math.Min(_minU, vertex.U);
            _maxU = Math.Max(_maxU, vertex.U);
            _minV = Math.Min(_minV, vertex.V);
            _maxV = Math.Max(_maxV, vertex.V);
            _minQ = Math.Min(_minQ, vertex.Q);
            _maxQ = Math.Max(_maxQ, vertex.Q);
        }

        _vertices++;
        _sumR += vertex.R;
        _sumG += vertex.G;
        _sumB += vertex.B;
        _sumA += vertex.A;
    }

    /// <summary>The audit row: the counts, the vertex statistics and every captured register decoded.</summary>
    public GsMaterialAuditRow ToRow()
    {
        var divisor = (double)Math.Max(1, _vertices);
        var tex0 = new GsTex0(_tex0);
        var tex1 = new GsTex1(_tex1);
        var clamp = new GsClamp(_clamp);
        var alpha = new GsAlpha(_alpha);
        var test = new GsTest(_test);
        var texa = new GsTexa(_texa);
        var zbuf = new GsZbuf(_zbuf);
        return new GsMaterialAuditRow
        {
            Key = Key,
            Primitive = _primitive,
            Prim = GsReplayAudit.Hex16(_prim),
            ContextIndex = _contextIndex,
            TextureEnabled = GsBits.Flag(_prim, 4),
            FogEnabled = GsBits.Flag(_prim, 5),
            AlphaBlendEnabled = GsBits.Flag(_prim, 6),
            FixedTextureCoordinates = GsBits.Flag(_prim, 8),
            Draws = Draws,
            MissingTextureDraws = MissingTextureDraws,
            PixelsWritten = PixelsWritten,
            FirstDrawIndex = FirstDrawIndex,
            LastDrawIndex = LastDrawIndex,
            Bounds = Bounds,
            MinR = _minR,
            MaxR = _maxR,
            AvgR = _sumR / divisor,
            MinG = _minG,
            MaxG = _maxG,
            AvgG = _sumG / divisor,
            MinB = _minB,
            MaxB = _maxB,
            AvgB = _sumB / divisor,
            MinA = _minA,
            MaxA = _maxA,
            AvgA = _sumA / divisor,
            MinU = _minU,
            MaxU = _maxU,
            MinV = _minV,
            MaxV = _maxV,
            MinQ = _minQ,
            MaxQ = _maxQ,
            Tex0 = GsReplayAudit.Hex16(_tex0),
            TextureTbp = tex0.Tbp,
            TextureTbw = tex0.Tbw,
            TexturePsm = tex0.Psm,
            TextureWidth = tex0.Width,
            TextureHeight = tex0.Height,
            TextureTcc = tex0.Tcc,
            TextureTfx = tex0.Tfx,
            TextureCbp = tex0.Cbp,
            TextureCpsm = tex0.Cpsm,
            TextureCsm = tex0.Csm,
            TextureCsa = tex0.Csa,
            TextureCld = tex0.Cld,
            Tex1 = GsReplayAudit.Hex16(_tex1),
            Tex1Lcm = tex1.Lcm,
            Tex1Mxl = tex1.Mxl,
            Tex1Mmag = tex1.Mmag,
            Tex1Mmin = tex1.Mmin,
            Clamp = GsReplayAudit.Hex16(_clamp),
            ClampWms = clamp.Wms,
            ClampWmt = clamp.Wmt,
            ClampMinUOrMask = clamp.MinU,
            ClampMaxUOrFix = clamp.MaxU,
            ClampMinVOrMask = clamp.MinV,
            ClampMaxVOrFix = clamp.MaxV,
            Alpha = GsReplayAudit.Hex16(_alpha),
            AlphaA = alpha.A,
            AlphaB = alpha.B,
            AlphaC = alpha.C,
            AlphaD = alpha.D,
            AlphaFix = alpha.Fix,
            Test = GsReplayAudit.Hex16(_test),
            AlphaTestEnabled = test.Ate,
            AlphaTestMethod = test.Atst,
            AlphaRef = test.Aref,
            AlphaFailMode = test.Afail,
            DestinationAlphaTestEnabled = test.Date,
            DestinationAlphaTestMode = test.Datm,
            DepthTestEnabled = test.Zte,
            DepthTestMethod = test.Ztst,
            Texa = GsReplayAudit.Hex16(_texa),
            TexaTa0 = texa.Ta0,
            TexaAem = texa.Aem,
            TexaTa1 = texa.Ta1,
            FogColor = GsReplayAudit.Hex16(_fogCol),
            FramebufferKey = _framebufferKey,
            FramebufferFbp = _target.Fbp,
            FramebufferFbw = _target.Fbw,
            FramebufferPsm = _target.Psm,
            FramebufferMask = _target.Fbmsk,
            Zbuf = GsReplayAudit.Hex16(_zbuf),
            Zbp = zbuf.Zbp,
            Zpsm = zbuf.FormatField,
            Zmask = zbuf.Masked,
            Scissor = GsReplayAudit.Hex16(_scissor),
            ScissorX0 = _scissorRect.X0,
            ScissorY0 = _scissorRect.Y0,
            ScissorX1 = _scissorRect.X1,
            ScissorY1 = _scissorRect.Y1,
            DitherEnabled = GsBits.Flag(_dthe, 0),
            FramebufferAlphaWriteEnabled = GsBits.Flag(_fba, 0)
        };
    }
}
