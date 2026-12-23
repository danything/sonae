using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Sonae.Model;

namespace Sonae;

/// <summary>
/// VOICEVOX CORE (C の API) で 1 つの文を音にする。合成だけの子プロセス (`sonae --speech`。SpeechChild) の中だけで使う。
/// 使うものは実行ファイルの隣の <c>../lib/voicevox</c> (src/voicevox/fetch.sh が並べる)。環境変数では替えない
/// </summary>
sealed unsafe partial class SpeechCore
{
    /// <summary>剣崎雌雄 (ノーマル)。4.vvm に入っている</summary>
    const uint Style = 21;

    public static string Dir { get; } = Path.Combine(AppContext.BaseDirectory, "../lib/voicevox");

    readonly nint synthesizer;

    static string Library(string name) => Path.GetFullPath(Path.Combine(Dir,
        OperatingSystem.IsWindows() ? $"{name}.dll" : OperatingSystem.IsMacOS() ? $"lib{name}.dylib" : $"lib{name}.so"));

    public SpeechCore(int threads)
    {
        NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), (name, _, _) => name == Name ? NativeLibrary.Load(Library(Name)) : 0);
        Ok(voicevox_onnxruntime_load_once(Library("voicevox_onnxruntime"), out var runtime));
        Ok(voicevox_open_jtalk_rc_new(Path.GetFullPath(Path.Combine(Dir, "dic")), out var jtalk));
        Ok(voicevox_synthesizer_new(runtime, jtalk, new() { Acceleration = 1, Threads = (ushort)threads }, out synthesizer));
        Ok(voicevox_voice_model_file_open(Path.GetFullPath(Path.Combine(Dir, "4.vvm")), out var model));
        Ok(voicevox_synthesizer_load_voice_model(synthesizer, model, 0));
        voicevox_voice_model_file_delete(model);
        // 地名の読み。ここで入れるので、この子が作る音はいつも同じ読みになる
        var words = voicevox_user_dict_new();
        var id = stackalloc byte[16];
        foreach (var r in Readings.All)
            fixed (byte* surface = Encoding.UTF8.GetBytes(r.Surface + "\0"), pronunciation = Encoding.UTF8.GetBytes(r.Pronunciation + "\0"))
            {
                // 固有名詞 (0)・優先度はいちばん高く
                var word = new Word { Surface = surface, Pronunciation = pronunciation, Accent = (nuint)r.Accent, Type = 0, Priority = 10 };
                Ok(voicevox_user_dict_add_word(words, &word, id));
            }
        Ok(voicevox_open_jtalk_rc_use_user_dict(jtalk, words));
        voicevox_user_dict_delete(words);
    }

    /// <summary>before・after は前と後ろの無音 (秒)</summary>
    public byte[] Synthesize(string text, double before, double after)
    {
        Ok(voicevox_synthesizer_create_audio_query(synthesizer, text, Style, out var json));
        var query = JsonNode.Parse(Take(json))!.AsObject();
        var phrases = query["accent_phrases"]!.AsArray();
        if (Accents.Apply(phrases))
        {
            Ok(voicevox_synthesizer_replace_mora_data(synthesizer, phrases.ToJsonString(Json.NodeOptions), Style, out json));
            query["accent_phrases"] = JsonNode.Parse(Take(json));
        }
        query["prePhonemeLength"] = before;
        query["postPhonemeLength"] = after;
        Ok(voicevox_synthesizer_synthesis(synthesizer, query.ToJsonString(Json.NodeOptions), Style, 1, out var size, out var bytes));
        var wav = new ReadOnlySpan<byte>(bytes, (int)size).ToArray();
        voicevox_bytes_free(bytes);
        return wav;
    }

    static void Ok(int code)
    {
        if (code != 0) throw new InvalidOperationException($"VOICEVOX CORE {code}: {Marshal.PtrToStringUTF8((nint)voicevox_error_result_to_message(code))}");
    }

    static string Take(byte* json)
    {
        var text = Marshal.PtrToStringUTF8((nint)json)!;
        voicevox_string_free(json);
        return text;
    }

    // --- C の API (voicevox_core.h) ---

    const string Name = "voicevox_core";

    [StructLayout(LayoutKind.Sequential)]
    struct InitializeOptions
    {
        public int Acceleration;
        public ushort Threads;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Word
    {
        public byte* Surface;
        public byte* Pronunciation;
        public nuint Accent;
        public int Type;
        public byte Priority;
    }

    // 1 つの値だけの options の構造体は、その値のまま渡せる
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int voicevox_onnxruntime_load_once(string filename, out nint runtime);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int voicevox_open_jtalk_rc_new(string dir, out nint jtalk);
    [LibraryImport(Name)]
    private static partial int voicevox_open_jtalk_rc_use_user_dict(nint jtalk, nint dict);
    [LibraryImport(Name)]
    private static partial nint voicevox_user_dict_new();
    [LibraryImport(Name)]
    private static partial int voicevox_user_dict_add_word(nint dict, Word* word, byte* uuid);
    [LibraryImport(Name)]
    private static partial void voicevox_user_dict_delete(nint dict);
    [LibraryImport(Name)]
    private static partial int voicevox_synthesizer_new(nint runtime, nint jtalk, InitializeOptions options, out nint synthesizer);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int voicevox_voice_model_file_open(string path, out nint model);
    [LibraryImport(Name)]
    private static partial void voicevox_voice_model_file_delete(nint model);
    [LibraryImport(Name)]
    private static partial int voicevox_synthesizer_load_voice_model(nint synthesizer, nint model, int onExisting);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int voicevox_synthesizer_create_audio_query(nint synthesizer, string text, uint style, out byte* json);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int voicevox_synthesizer_replace_mora_data(nint synthesizer, string phrases, uint style, out byte* json);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int voicevox_synthesizer_synthesis(nint synthesizer, string query, uint style, byte upspeak, out nuint size, out byte* wav);
    [LibraryImport(Name)]
    private static partial void voicevox_string_free(byte* text);
    [LibraryImport(Name)]
    private static partial void voicevox_bytes_free(byte* bytes);
    [LibraryImport(Name)]
    private static partial byte* voicevox_error_result_to_message(int code);
}
