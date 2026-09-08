namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed partial class ThawGraphFile
{
    private sealed partial class GraphReader
    {
        private int _nativeFields;

        // Audited i/h constructors only: post-load layout, font lookup filling,
        // selection changes and action execution are deliberately not applied.
        private void ReadNativeObject(ThawGraphNode node)
        {
            var fields = new List<ThawGraphNativeField>();
            node.NativeFields = fields;
            switch (node.Type)
            {
                case 11:
                case 21:
                    var count = Count(Compact(), "short array");
                    if (node.Type == 11)
                    {
                        count = Count(checked(count * 8), "glyph short array");
                    }

                    ReserveIntegers(count);
                    node.IntegerValues = Enumerable.Range(0, count).Select(_ => (int)Compact()).ToArray();
                    break;
                case 9:
                    var length = Count(Compact(), "font lookup allocation");
                    if (length == 0)
                    {
                        throw Invalid("Font lookup allocation is empty");
                    }

                    ReserveIntegers(length);
                    node.IntegerValues = new int[length];
                    node.IntegerValues[0] = Compact(); // Remaining native short[] elements start at zero.
                    break;
                case 10:
                    Reference("s.m", 11, false);
                    Reference("s.b", -21);
                    break;
                case 8:
                    Reference("c.y", 9, false);
                    Reference("c.j", 10);
                    break;
                case 1: ImageObject(); break;
                case 4: Container(); break;
                case 5:
                    Base();
                    Boolean("u.discardedBoolean");
                    Short("u.b");
                    Short("u.a");
                    Short("u.c");
                    break;
                case 6:
                    Container();
                    Reference("h.bm", -58);
                    Boolean("h.bJ");
                    Boolean("h.q");
                    Boolean("h.k");
                    SignedByte("h.j");
                    SignedByte("h.N");
                    break;
                case 14:
                    ImageObject();
                    Reference("h.aU", -57);
                    Int("h.d");
                    break;
                case 15:
                case 18:
                    Overlay();
                    if (node.Type == 15)
                    {
                        Int("h.selection");
                        Boolean("h.F");
                        Boolean("h.k");
                    }

                    break;
                case 16:
                    Base();
                    Reference("h.be", 17, false);
                    Reference("h.w", 8, false);
                    SignedByte("h.N");
                    Short("h.discardedShort");
                    Boolean("h.q");
                    break;
                case 19:
                    Int("k.e");
                    Boolean("k.d");
                    Int("k.f");
                    var events = Count(Short("k.count"), "event list");
                    for (var index = 0; index < events; index++)
                    {
                        Reference($"k.c[{index}]", -1);
                    }

                    break;
                case 20:
                    Reference("e.b", -1);
                    Int("e.f");
                    Boolean("e.enabled");
                    SignedByte("a.e");
                    Reference("a.h", 21, false);
                    break;
                default:
                    throw new NotSupportedException(
                        $"Object type {node.Type} at member offset {node.Offset} is not decoded yet.");
            }

            void Add(ThawGraphNativeField field)
            {
                if (++_nativeFields > MaximumNodes)
                {
                    throw Invalid("Native field budget exceeded");
                }

                fields.Add(field);
            }

            int Scalar(string name, string storage, Func<int> read)
            {
                var offset = _position;
                var value = read();
                Add(new ThawGraphNativeField(name, offset, storage, value, null));
                return value;
            }

            int Short(string name)
            {
                return Scalar(name, "compact signed short", () => Compact());
            }

            int Int(string name)
            {
                return Scalar(name, "BE32 signed integer", Integer);
            }

            void Boolean(string name)
            {
                Scalar(name, "raw boolean byte", () => Byte());
            }

            void SignedByte(string name)
            {
                Scalar(name, "signed byte", () => unchecked((sbyte)Byte()));
            }

            void Reference(string name, short type = 0, bool typed = true)
            {
                var offset = _position;
                var target = Object(type, typed);
                Add(new ThawGraphNativeField(name, offset, "object reference", null, HandleNodeIndex(target),
                    HandleMemberIndex(target)));
            }

            void Base()
            {
                Short("m.ab");
                Short("m.bI");
                Short("m.bB");
                Short("m.aQ");
                Scalar("m.bHFlags", "raw flags byte", () => Byte());
            }

            void Container()
            {
                Base();
                Short("h.ao");
                Short("h.aH");
                Boolean("h.h");
                SignedByte("h.by");
                var children = Count(Short("h.childCount"), "container children");
                for (var index = 0; index < children; index++)
                {
                    Reference($"h.children[{index}]", -58);
                }
            }

            void ImageObject()
            {
                Base();
                Reference("h.g", -21);
                Boolean("h.q");
                Boolean("h.bJ");
                Boolean("h.discardedBoolean0");
                Boolean("h.discardedBoolean1");
                Short("h.discardedShort");
            }

            void Overlay()
            {
                Container();
                Reference("h.bF", 6);
                Reference("h.aX", 6);
                Reference("h.bw", 4);
                Boolean("h.q");
                Boolean("h.bJ");
                var children = Count(Int("h.ag"), "overlay children");
                for (var index = 0; index < children; index++)
                {
                    Reference($"h.ba[{index}]", -58);
                }
            }
        }
    }
}
