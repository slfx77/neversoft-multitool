namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

internal readonly record struct Ps2GeomGsContextScan(Ps2GeomGsContext Context, GsRegisterMask Present)
{
    internal Ps2GeomReflectionLane? ReflectionLane { get; init; }

    public bool HasRegisters => Present != GsRegisterMask.None || Context.InvalidatesPrim;

    public Ps2GeomGsContext MergeWith(Ps2GeomGsContext inherited)
    {
        var merged = inherited;
        merged.DrawPrimTemplate = Context.DrawPrimTemplate;
        merged.DrawDispatch = Context.DrawDispatch;
        merged.DepthTag = Context.DepthTag;
        merged.DrawSingleSided = Context.DrawSingleSided;
        merged.InvalidatesPrim = Context.InvalidatesPrim;
        if (Context.InvalidatesPrim)
        {
            merged.Present &= ~GsRegisterMask.Prim;
            merged.Prim = 0;
        }
        merged.Present |= Present;
        if ((Present & GsRegisterMask.Prim) != 0)
        {
            merged.Prim = Context.Prim;
        }
        if ((Present & GsRegisterMask.Prmodecont) != 0)
        {
            merged.Prmodecont = Context.Prmodecont;
        }
        if ((Present & GsRegisterMask.Prmode) != 0)
        {
            merged.Prmode = Context.Prmode;
        }
        if ((Present & GsRegisterMask.Zbuf1) != 0)
        {
            merged.Zbuf1 = Context.Zbuf1;
        }

        if ((Present & GsRegisterMask.Tex0) != 0)
        {
            merged.Tex0 = Context.Tex0;
        }

        if ((Present & GsRegisterMask.Tex1) != 0)
        {
            merged.Tex1 = Context.Tex1;
        }

        if ((Present & GsRegisterMask.MipTbp1) != 0)
        {
            merged.MipTbp1 = Context.MipTbp1;
        }

        if ((Present & GsRegisterMask.MipTbp2) != 0)
        {
            merged.MipTbp2 = Context.MipTbp2;
        }

        if ((Present & GsRegisterMask.Clamp1) != 0)
        {
            merged.Clamp1 = Context.Clamp1;
        }

        if ((Present & GsRegisterMask.Alpha1) != 0)
        {
            merged.Alpha1 = Context.Alpha1;
        }

        if ((Present & GsRegisterMask.Test1) != 0)
        {
            merged.Test1 = Context.Test1;
        }

        if ((Present & GsRegisterMask.Texa) != 0)
        {
            merged.Texa = Context.Texa;
        }

        if ((Present & GsRegisterMask.Frame1) != 0)
        {
            merged.Frame1 = Context.Frame1;
        }

        if ((Present & GsRegisterMask.Dimx) != 0)
        {
            merged.Dimx = Context.Dimx;
        }

        if ((Present & GsRegisterMask.Dthe) != 0)
        {
            merged.Dthe = Context.Dthe;
        }

        if ((Present & GsRegisterMask.Fba1) != 0)
        {
            merged.Fba1 = Context.Fba1;
        }

        return merged;
    }
}
