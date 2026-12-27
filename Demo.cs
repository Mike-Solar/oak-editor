using System.Text.Json;
using System.Text.Json.Nodes;

namespace OakEffects;

// Everything in the opening composition is editable through the same v1 document.
internal static class Demo
{
    public static JsonObject Object(object data) => JsonSerializer.SerializeToNode(data)!.AsObject();
    private static int[] Size => [1280, 720];
    private static object Point(int t, double v) => new { time = new[] { t, 1 }, value = v };
    private static object Contour(params int[][] vertices) =>
        new
        {
            keys = new[] { new { time = new[] { 0, 1 }, vertices } }
        };
    private static int[] V(int x, int y, int ix = 0, int iy = 0, int ox = 0, int oy = 0) => [x, y, ix, iy, ox, oy];
    private static object Gradient(int[] a, int[] b, int y = 0) =>
        new
        {
            linear = new
            {
                from = new[] { 640, y },
                to = new[] { 640, 720 },
                stops = new object[] { new object[] { 0, a }, new object[] { 1, b } }
            }
        };
    private static object Art(object[] shapes, int width = 1280) => new { vector = new { size = new[] { width, 720 }, shapes } };

    public static JsonObject Title(ulong id, int width = 1280, int height = 720) => Object(new
    {
        id,
        name = L.T("Title"),
        source = new
        {
            text = new
            {
                size = new[] { Math.Max(1, width * 4 / 5), Math.Max(1, height / 2) },
                text = L.T("Title"),
                points = Math.Clamp(height / 12, 1, 512),
                rgba = new[] { 255, 245, 222, 255 }
            }
        },
        curves = new
        {
            x = new[] { Point(0, width / 10) },
            y = new[] { Point(0, height / 8) }
        }
    });
    public static JsonObject Shape(ulong id, int width = 1280, int height = 720)
    {
        int x = width / 2, y = height / 2, r = Math.Max(1, Math.Min(width, height) * 2 / 9);
        var diamond = new
        {
            contours = new[] { Contour(V(x, y - r), V(x + r, y), V(x, y + r), V(x - r, y)) },
            fill = new
            {
                linear = new
                {
                    from = new[] { x, y - r },
                    to = new[] { x, y + r },
                    stops = new object[]{
                new object[]{0,new[]{254,213,157,255}},new object[]{1,new[]{239,92,132,255}}}
                }
            },
            stroke = new
            {
                brush = new
                {
                    solid = new[] { 255, 243, 211, 255 }
                },
                width = 4,
                join = "round"
            }
        };
        return Object(new
        {
            id,
            name = "Diamond",
            source = new
            {
                vector = new
                {
                    size = new[] { width, height },
                    shapes = new[] { diamond }
                }
            }
        });
    }

    public static JsonObject Project()
    {
        var sky = new List<object> {new {
            contours=new[]{Contour(V(0,0),V(1280,0),V(1280,720),V(0,720))},
            fill=new {linear=new {from=new[]{640,0},to=new[]{640,720},stops=new object[]{
                new object[]{0,new[]{39,29,88,255}},new object[]{0.42,new[]{163,83,147,255}},
                new object[]{0.72,new[]{253,135,104,255}},new object[]{1,new[]{255,203,122,255}}}}}
        }};
        var random = new Random(7);
        for (int i = 0; i < 78; i++)
        {
            int x = random.Next(24, 1256), y = random.Next(14, 320), r = i % 9 == 0 ? 4 : 1;
            sky.Add(new
            {
                contours = new[] { Contour(V(x, y - 2 * r), V(x + r, y), V(x, y + 2 * r), V(x - r, y)) },
                fill = new
                {
                    solid = new[] { 255, 244, 222, random.Next(75, 235) }
                }
            });
        }
        var horizon = Art([new {
            contours=new[]{Contour(V(-90,495),V(173,390,-65,42,50,-30),V(365,446,-65,10,62,-16),
                V(566,410,-49,-23,48,29),V(777,477),V(1050,360,-132,25,62,-15),
                V(1380,454),V(1380,740),V(-90,740))},
            fill=Gradient([120,63,133,255],[51,35,96,255],365)
        }], 1340);
        var ridge = Art([new {
            contours=new[]{Contour(V(-80,488),V(230,534,-98,-23,120,19),V(575,581,-120,2,90,0),
                V(989,457,-130,9,113,3),V(1390,520),V(1390,750),V(-80,750))},
            fill=Gradient([70,43,111,255],[28,22,66,255],450)
        }, new {
            contours=new[]{Contour(V(-40,537),V(365,605,-99,-42,131,44),V(856,624,-80,13,117,-27),
                V(1350,530),V(1350,740),V(-40,740))},
            fill=Gradient([39,30,82,255],[15,15,42,255],530)
        }], 1340);
        return Object(new
        {
            version = 1,
            root = new
            {
                size = Size,
                duration = new[] { 8, 1 },
                layers = new object[]{
            new {id=1,name="Twilight sky",source=Art(sky.ToArray())},
            new {id=2,name="Setting sun",source=new {ellipse=new {size=new[]{390,390},rgba=new[]{255,204,123,255}}},
                curves=new {x=new[]{Point(0,445)},y=new[]{Point(0,196),Point(4,254),Point(8,196)}}},
            new {id=3,name="Far mountains",source=horizon,curves=new{x=new[]{Point(0,0),Point(4,-38),Point(8,0)}}},
            new {id=4,name="Near ridge",source=ridge,curves=new{x=new[]{Point(0,-60),Point(4,0),Point(8,-60)}}},
            new {id=5,name="Solstice",source=new {text=new {size=new[]{940,126},text="S O L S T I C E",points=70,rgba=new[]{255,246,227,255}}},
                curves=new {x=new[]{Point(0,345)},y=new[]{Point(0,64),Point(4,88),Point(8,64)}}}
        }
            }
        });
    }
}
