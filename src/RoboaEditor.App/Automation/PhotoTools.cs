using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RoboaEditor.App.Photo;

namespace RoboaEditor.App.Automation;

/// <summary>
/// AI에게 보낸 사진 그림 하나. AI는 줄인 그림을 보고 자리를 짚으므로, 그 그림의 자리를 사진의 픽셀로 바꿀 값을 기억해 둔다.
/// Layout은 그때 사진의 PhotoEditor.Layout이고, 그 뒤로 달라졌으면 이 그림의 자리는 쓸 수 없다.
/// </summary>
internal sealed record PhotoView(string Id, double Scale, double X, double Y, int Width, int Height, int Layout)
{
    public static PhotoView Exact(int width, int height, int layout = 0) => new("", 1, 0, 0, width, height, layout);
}

/// <summary>AI가 보이는 탭의 사진을 보고(view_image) 고치고(edit_image) 저장하는(save_image) 도구의 정의와 인자 읽기. 실제로 고치는 것은 PhotoSteps다.</summary>
internal static class PhotoTools
{
    public const int DefaultViewSide = 1568;
    private const int MaxViewSide = 2576;

    private static readonly string[] Ops =
    [
        "crop", "rotate", "flip", "resize", "adjust", "auto", "grayscale", "sepia", "invert", "blur", "sharpen", "pixelate", "fill", "erase",
        "remove_background", "text", "rect", "ellipse", "line", "arrow", "draw", "overlay", "undo", "redo", "reset",
    ];

    // 사진의 자리나 크기가 달라지는 고치기. 뒤에 자리를 짚는 고치기가 오면 AI가 본 그림과 어긋난다.
    private static readonly string[] Moving = ["crop", "rotate", "flip", "resize"];

    // x·y·width·height를 네모 범위로 읽는 고치기. 나머지는 x·y가 점이거나 width가 줄 바꿀 너비다.
    private static readonly string[] Areal =
        ["crop", "adjust", "grayscale", "sepia", "invert", "blur", "sharpen", "pixelate", "fill", "erase", "rect", "ellipse"];

    public static bool Handles(string tool) => tool is "view_image" or "edit_image" or "save_image";

    public static Task<AutomationResult> RunAsync(ViewerPane pane, string tool, JsonElement args) => tool switch
    {
        "view_image" => pane.ViewImageAsync(args),
        "edit_image" => pane.EditImageAsync(args),
        _ => pane.SaveImageAsync(args),
    };

    public static IEnumerable<JsonObject> Definitions()
    {
        static JsonObject Number(string description) => new() { ["type"] = "number", ["description"] = description };
        static JsonObject Words(string description) => new() { ["type"] = "string", ["description"] = description };

        yield return AutomationTools.Tool("view_image",
            "보이는 탭의 사진을 그림으로 봅니다(앱 화면 없이 사진만). 큰 사진은 줄여서 보내고 크기와 view 이름(v1 등)을 알려 줍니다. " +
            "이 그림에서 짚은 자리를 쓰려면 edit_image에 그 view를 함께 줍니다. 작은 것은 x·y·width·height로 그 부분만 크게 봅니다. 투명한 곳은 바둑판으로 보입니다.",
            new JsonObject
            {
                ["x"] = Number("볼 부분의 왼쪽(view를 주면 그 그림 기준)"), ["y"] = Number("위쪽"), ["width"] = Number("너비"), ["height"] = Number("높이"),
                ["view"] = Words("x·y·width·height를 짚은 그림의 이름"),
                ["max_size"] = new JsonObject { ["type"] = "integer", ["description"] = $"긴 변의 최대 픽셀(기본 {DefaultViewSide}, 최대 {MaxViewSide})" },
            });
        yield return AutomationTools.Tool("edit_image",
            "보이는 탭의 사진을 고칩니다. 보던 탭은 그대로 두고 고친 편집본을 저장하지 않은 채 새 탭으로 띄우며, 편집본이 보이는 동안에는 거기에 이어서 고칩니다. edits를 순서대로 한 번에 적용하고, 하나라도 틀리면 아무것도 바꾸지 않으며, 실행 취소 한 번으로 되돌아갑니다. 고친 사진을 그림으로 돌려주니 보고 다듬습니다. " +
            "파일에 저장하지는 않습니다. 자리와 길이는 view를 주면 그 그림의 픽셀, 없으면 원래 사진의 픽셀이고 왼쪽 위가 0,0입니다. " +
            "crop·rotate·flip·resize를 하면 자리가 바뀌므로, 그 뒤에 자리를 쓰는 고치기는 돌려받은 그림의 새 view로 따로 부릅니다.\n" +
            "op: crop{x,y,width,height}, rotate{angle 시계 방향,keep_corners? 자르지 않고 빈 모서리를 투명하게 남기기, 없으면 원래 비율대로 빈 곳 없는 안쪽만 남김}, flip{direction:horizontal|vertical}, resize{width?,height? 사진의 실제 픽셀}, " +
            "adjust{brightness?,contrast?,saturation?,temperature?,shadows?,highlights? 각 -100~100}, auto(밝기 자동), grayscale, sepia, invert, " +
            "blur{radius?}, sharpen{amount? 0~100}, pixelate{block?} 모자이크(글씨나 얼굴을 가릴 때는 block을 비워 두면 알아볼 수 없게 크게 잡고, 결과에서 읽히지 않는지 꼭 확인), fill{color}, erase 투명하게 지우기, remove_background{level? -10~10} 단색에 가까운 배경만, " +
            "text{text,x,y,size?,color?,font?,bold?,italic?,align?,width? 줄 바꿀 너비,background?,outline?}, rect·ellipse{x,y,width,height,color?,thickness?,fill?}, " +
            "line·arrow{x,y,x2,y2,color?,thickness?}, draw{points:[[x,y]..],color?,thickness?}, overlay{path,x,y,width?,height?,opacity? 0~1,angle?} 다른 그림 얹기. " +
            "adjust·grayscale·sepia·invert·blur·sharpen·pixelate·fill·erase는 x,y,width,height,shape?:rect|ellipse,feather?로 일부만 고칩니다(없으면 전체, fill·erase는 꼭 필요). " +
            "undo·redo·reset은 혼자 씁니다. 색은 #RRGGBB, #AARRGGBB, 영어 이름입니다. 없는 것을 새로 그려 넣거나 물건을 감쪽같이 지우는 일은 하지 못합니다.",
            new JsonObject
            {
                ["edits"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject { ["op"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Ops.Select(o => (JsonNode)o).ToArray()) } },
                        ["required"] = new JsonArray("op"),
                        ["additionalProperties"] = true,
                    },
                },
                ["view"] = Words("자리를 짚은 그림의 이름(view_image나 edit_image가 알려 준 것)"),
                ["show"] = new JsonObject { ["type"] = "boolean", ["description"] = "고친 사진을 그림으로 돌려줄지(기본 true)" },
            },
            "edits");
        yield return AutomationTools.Tool("save_image",
            "보이는 탭에서 고친 사진(편집본)을 저장합니다. 사용자가 저장하라고 했을 때만 씁니다. 아무것도 주지 않으면 원본은 두고 옆에 '이름-편집' 새 파일로 저장하고, overwrite가 true면 원본을 덮어씁니다(사용자가 원할 때만). " +
            "path로 다른 자리나 형식(jpg·png·bmp·tif)을 정할 수 있습니다. 투명한 곳을 남기려면 png로 저장합니다.",
            new JsonObject
            {
                ["path"] = Words("저장할 전체 경로"),
                ["overwrite"] = new JsonObject { ["type"] = "boolean", ["description"] = "이미 있는 파일(path가 없으면 원본)을 덮어쓸지" },
                ["quality"] = new JsonObject { ["type"] = "integer", ["description"] = "JPG 품질 1~100(기본 92)" },
            });
    }

    // ---- 인자 읽기

    public static double? Number(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.Number) return value.GetDouble();
        if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return parsed;
        throw new EditException($"{name}은(는) 숫자여야 해요");
    }

    private static double Need(JsonElement edit, string op, string name) => Number(edit, name) ?? throw new EditException($"{op}에는 {name} 값이 필요해요");

    private static double Percent(JsonElement edit, string name) => Math.Clamp(Number(edit, name) ?? 0, -100, 100);

    private static Color? Tint(JsonElement edit, string name)
    {
        if (DocumentTools.Text(edit, name) is not { Length: > 0 } text) return null;
        try
        {
            return (Color)ColorConverter.ConvertFromString(text);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            throw new EditException($"{name}의 색 \"{text}\"을(를) 알 수 없어요. #RRGGBB나 red 같은 영어 이름으로 적어 주세요");
        }
    }

    /// <summary>args의 x·y·width·height를 사진의 픽셀로 바꾼 네모. 넷 다 없으면 null.</summary>
    public static Rect? Area(JsonElement args, string op, PhotoView view)
    {
        if (Number(args, "x") is null && Number(args, "y") is null && Number(args, "width") is null && Number(args, "height") is null) return null;
        double width = Need(args, op, "width") * view.Scale, height = Need(args, op, "height") * view.Scale;
        if (width <= 0 || height <= 0) throw new EditException($"{op}의 width와 height는 0보다 커야 해요");
        return new Rect(view.X + Need(args, op, "x") * view.Scale, view.Y + Need(args, op, "y") * view.Scale, width, height);
    }

    /// <summary>되돌리기처럼 혼자 쓰는 고치기면 그 이름, 아니면 null.</summary>
    public static string? HistoryOp(JsonElement edits)
    {
        var ops = DocumentTools.Edits(edits).Select(e => DocumentTools.Text(e, "op")).ToList();
        var history = ops.FirstOrDefault(o => o is "undo" or "redo" or "reset");
        return history is null ? null : ops.Count == 1 ? history : throw new EditException($"{history}은(는) 다른 고치기와 함께 쓸 수 없어요. 따로 불러 주세요");
    }

    /// <summary>edits를 고치기들로 바꾼다. load는 overlay가 얹을 그림을 읽는다.</summary>
    public static List<PhotoStep> Build(JsonElement edits, PhotoView view, Func<string, BitmapSource> load)
    {
        var steps = new List<PhotoStep>();
        string? moved = null;
        foreach (var edit in DocumentTools.Edits(edits))
        {
            var op = DocumentTools.Text(edit, "op") ?? throw new EditException("op이 필요해요");
            if (!Ops.Contains(op)) throw new EditException($"모르는 op이에요: {op}. 쓸 수 있는 것: {string.Join(", ", Ops)}");
            if (moved is not null && op != "resize" && (Number(edit, "x") is not null || op == "draw"))
                throw new EditException($"{moved} 뒤에는 자리가 바뀌어 있어요. {moved}까지만 먼저 하고, 돌려받은 그림을 보고 {op}을(를) 따로 불러 주세요");
            steps.Add(Step(edit, op, view, load));
            if (Moving.Contains(op)) moved = op;
        }
        return steps;
    }

    private static PhotoStep Step(JsonElement edit, string op, PhotoView view, Func<string, BitmapSource> load)
    {
        double X(string name) => view.X + Need(edit, op, name) * view.Scale;
        double Y(string name) => view.Y + Need(edit, op, name) * view.Scale;
        double? Length(string name) => Number(edit, name) is { } value ? value > 0 ? value * view.Scale : throw new EditException($"{op}의 {name}은(는) 0보다 커야 해요") : null;
        double longest = Math.Max(view.Width, view.Height);
        var color = Tint(edit, "color");
        Region? region = Areal.Contains(op) && Area(edit, op, view) is { } area
            ? new Region(area, DocumentTools.Text(edit, "shape") is "ellipse", Math.Max(0, Number(edit, "feather") ?? 0) * view.Scale)
            : null;
        Region Required() => region ?? throw new EditException($"{op}에는 x, y, width, height가 필요해요");
        double Smaller() => region is { } r ? Math.Min(r.Bounds.Width, r.Bounds.Height) : longest / 4;

        switch (op)
        {
            case "crop": return PhotoSteps.Crop(Required().Bounds);
            case "rotate": return PhotoSteps.Rotate(Need(edit, op, "angle"), DocumentTools.Flag(edit, "keep_corners"));
            case "flip":
                return DocumentTools.Text(edit, "direction") switch
                {
                    "horizontal" => PhotoSteps.Flip(true),
                    "vertical" => PhotoSteps.Flip(false),
                    _ => throw new EditException("flip의 direction은 horizontal(좌우)이나 vertical(위아래)이에요"),
                };
            case "resize": return PhotoSteps.Resize(Number(edit, "width"), Number(edit, "height"));
            case "adjust":
                var tone = new Tone(Percent(edit, "brightness"), Percent(edit, "contrast"), Percent(edit, "saturation"),
                    Percent(edit, "temperature"), Percent(edit, "shadows"), Percent(edit, "highlights"));
                return tone.IsNeutral
                    ? throw new EditException("adjust에는 brightness, contrast, saturation, temperature, shadows, highlights 가운데 하나가 필요해요")
                    : PhotoSteps.Adjust(tone, region);
            case "auto": return PhotoSteps.AutoLevels();
            case "grayscale": return PhotoSteps.Grayscale(region);
            case "sepia": return PhotoSteps.Sepia(region);
            case "invert": return PhotoSteps.Invert(region);
            case "blur": return PhotoSteps.Blur(Length("radius") ?? (region is null ? longest / 150 : Smaller() / 4), region);
            case "sharpen": return PhotoSteps.Sharpen(Math.Clamp(Number(edit, "amount") ?? 40, 0, 100), region);
            case "pixelate": return PhotoSteps.Pixelate(Length("block") ?? Smaller() / 3, region);
            case "fill": return PhotoSteps.Fill(Required(), color ?? throw new EditException("fill에는 color가 필요해요"));
            case "erase": return PhotoSteps.Erase(Required());
            case "remove_background": return PhotoSteps.RemoveBackground((int)Math.Clamp(Number(edit, "level") ?? 0, -10, 10));
            case "text":
                var text = DocumentTools.Text(edit, "text") is { Length: > 0 } words ? words : throw new EditException("text에는 넣을 글(text)이 필요해요");
                return PhotoSteps.Text(text, new Point(X("x"), Y("y")), new TextLook(Length("size") ?? view.Height / 20.0, color ?? Colors.White,
                    DocumentTools.Text(edit, "font"), DocumentTools.Flag(edit, "bold"), DocumentTools.Flag(edit, "italic"), Tint(edit, "background"), Tint(edit, "outline"), Length("width"),
                    DocumentTools.Text(edit, "align") switch { "center" => TextAlignment.Center, "right" => TextAlignment.Right, _ => TextAlignment.Left }));
            case "rect" or "ellipse":
                var box = Required().Bounds;
                return PhotoSteps.Shape(op == "rect" ? ShapeKind.Rectangle : ShapeKind.Ellipse, box.TopLeft, box.BottomRight, color ?? Colors.Red, Length("thickness") ?? longest / 250, Tint(edit, "fill"));
            case "line" or "arrow":
                return PhotoSteps.Shape(op == "line" ? ShapeKind.Line : ShapeKind.Arrow, new Point(X("x"), Y("y")), new Point(X("x2"), Y("y2")), color ?? Colors.Red, Length("thickness") ?? longest / 200);
            case "draw":
                return PhotoSteps.Stroke(Points(edit, view), color ?? Colors.Red, Length("thickness") ?? longest / 250);
            case "overlay":
                var path = DocumentTools.Text(edit, "path") ?? throw new EditException("overlay에는 얹을 그림의 전체 경로(path)가 필요해요");
                return PhotoSteps.Overlay(load(path), System.IO.Path.GetFileName(path), new Point(X("x"), Y("y")), Length("width"), Length("height"),
                    Number(edit, "opacity") ?? 1, Number(edit, "angle") ?? 0);
            default: throw new EditException($"모르는 op이에요: {op}");
        }
    }

    private static List<Point> Points(JsonElement edit, PhotoView view)
    {
        if (!edit.TryGetProperty("points", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0) throw new EditException("draw에는 points가 필요해요(예: [[10,20],[30,40]])");
        return list.EnumerateArray().Select(p =>
            p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 2 && p[0].ValueKind == JsonValueKind.Number && p[1].ValueKind == JsonValueKind.Number
                ? new Point(view.X + p[0].GetDouble() * view.Scale, view.Y + p[1].GetDouble() * view.Scale)
                : throw new EditException("points의 점은 [x, y] 모양이어야 해요")).ToList();
    }

    // ---- AI에게 보낼 그림

    /// <summary>사진(의 area 부분)을 긴 변이 maxSide를 넘지 않게 줄여 JPEG로 만든다. 투명한 곳은 바둑판 위에 얹어 알아볼 수 있게 한다.</summary>
    public static (string Image, PhotoView View) Render(BitmapSource photo, Rect? area, int? maxSide, string id, int layout)
    {
        var image = Pixels.From(photo);
        var part = image;
        double left = 0, top = 0;
        if (area is { } wanted)
        {
            var inside = Rect.Intersect(wanted, image.Bounds);
            if (inside.IsEmpty || inside.Width < 1 || inside.Height < 1) throw new EditException($"볼 부분이 사진({image.Width}×{image.Height}) 밖이에요");
            (left, top) = (Math.Round(inside.Left), Math.Round(inside.Top));
            part = PhotoSteps.Crop(inside).Apply(image);
        }
        var side = Math.Clamp(maxSide ?? DefaultViewSide, 64, MaxViewSide);
        var longest = Math.Max(part.Width, part.Height);
        // 작은 부분을 볼 때는 알아보기 쉽게 세 배까지 키운다.
        var factor = longest > side ? side / (double)longest : area is null ? 1 : Math.Min(3, side / (double)longest);
        var shown = PhotoSteps.Resample(part, Math.Max(1, (int)Math.Round(part.Width * factor)), Math.Max(1, (int)Math.Round(part.Height * factor)));
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(OnCheckerboard(shown).ToBitmap()));
        using var stream = new System.IO.MemoryStream();
        encoder.Save(stream);
        return (Convert.ToBase64String(stream.ToArray()), new PhotoView(id, part.Width / (double)shown.Width, left, top, image.Width, image.Height, layout));
    }

    private static Pixels OnCheckerboard(Pixels image)
    {
        if (!image.HasTransparency()) return image;
        var result = new Pixels(image.Width, image.Height, image);
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
            {
                var i = (y * image.Width + x) * 4;
                var board = (x / 12 + y / 12) % 2 == 0 ? 255 : 204;
                var alpha = image.Data[i + 3] / 255.0;
                for (var c = 0; c < 3; c++) result.Data[i + c] = Pixels.Byte(image.Data[i + c] * alpha + board * (1 - alpha));
                result.Data[i + 3] = 255;
            }
        return result;
    }
}
