using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Infrastructure.Voice;

namespace SextaFeira.Evals;

/// <summary>
/// Compara modelos de reconhecimento nas mesmas gravações. A pasta tem frases.txt (uma por linha) e 0.wav, 1.wav...
/// em 16 kHz mono. Com --record, abre uma página neste computador para a pessoa ler as frases; nada sai daqui.
/// </summary>
internal static class EarReport
{
    private const string Address = "http://localhost:5077/";

    public static async Task<int> RunAsync(string[] ears, string folder, bool record, bool cut)
    {
        var phrases = (await File.ReadAllLinesAsync(Path.Combine(folder, "frases.txt"))).Where(l => l.Trim().Length > 0).ToArray();
        var models = ears.Select(e => (Name: Path.GetFileName(e.TrimEnd('/', '\\')), Ear: Open(e))).ToList();
        if (record) await RecordAsync(phrases, folder, clip => models.Select(m => m.Ear(clip)).ToArray());

        var clips = Enumerable.Range(0, phrases.Length).Select(i => (Said: phrases[i], File: Path.Combine(folder, $"{i}.wav"))).Where(c => File.Exists(c.File)).ToList();
        var heard = new List<string[]>();
        foreach (var (name, ear) in models)
        {
            var (wrong, words, perfect, seconds, audio) = (0, 0, 0, 0.0, 0.0);
            var texts = new List<string>();
            foreach (var (said, file) in clips)
            {
                var samples = ReadWav(await File.ReadAllBytesAsync(file));
                var sw = Stopwatch.StartNew();
                texts.Add(cut ? string.Join(' ', Halves(samples).Select(h => ear(h))) : ear(samples));
                seconds += sw.Elapsed.TotalSeconds;
                audio += samples.Length / 16000.0;
                var errors = Errors(said, texts[^1]);
                (wrong, words, perfect) = (wrong + errors, words + Words(said).Length, perfect + (errors == 0 ? 1 : 0));
            }
            heard.Add([.. texts]);
            Console.WriteLine($"{name}: {100.0 * wrong / Math.Max(1, words):0.0}% das palavras erradas ({wrong} de {words}), {perfect} de {clips.Count} frases perfeitas, {1000 * seconds / Math.Max(1, clips.Count):0} ms por frase ({audio / Math.Max(1, clips.Count):0.0} s de áudio)");
        }
        for (var i = 0; i < clips.Count; i++)
            if (heard.Any(h => Errors(clips[i].Said, h[i]) > 0))
                Console.WriteLine($"\n  dito: {clips[i].Said}\n" + string.Join('\n', heard.Select((h, m) => $"  {(Errors(clips[i].Said, h[i]) == 0 ? "ok  " : "ERRO")} {models[m].Name}: {h[i]}")));
        return 0;
    }

    /// <summary>"whisper:small" é o Whisper desse tamanho. Terminando em ":sherpa", a pasta abre pelo sherpa-onnx; em ":leve", como no celular.</summary>
    private static Func<float[], string> Open(string ear)
    {
        if (ear.StartsWith("whisper:"))
        {
            var whisper = new WhisperSpeechToText(new WhisperOnly(ear[8..]), Microsoft.Extensions.Logging.Abstractions.NullLogger<WhisperSpeechToText>.Instance);
            whisper.PrepareAsync().Wait();
            return s => whisper.TranscribeAsync(Pcm.FromFloat(s)).Result.Text;
        }
        if (ear.EndsWith(":sherpa")) { var other = TransducerEar.Load(ear[..^7]); return s => TransducerEar.Decode(other, s); }
        var lean = ear.EndsWith(":leve");
        var parakeet = new Parakeet(lean ? ear[..^5] : ear, lean);
        return s => parakeet.Listen(s);
    }

    private sealed class WhisperOnly(string size) : Domain.Agent.ISettingsStore
    {
        public Domain.Agent.AssistantSettings Current { get; } = new() { Voice = { WhisperModel = size } };
        public Task SaveAsync(Domain.Agent.AssistantSettings s, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<Domain.Agent.AssistantSettings>? Changed { add { } remove { } }
    }

    /// <summary>--say frases.txt --voice pasta --folder saída: grava as frases na voz da Erinome, para ouvir palavras que ninguém gravou.</summary>
    public static int Say(string phrases, string voice, string folder)
    {
        using var tts = new PocketTts(voice, 4);
        var lines = File.ReadAllLines(phrases).Where(l => l.Trim().Length > 0).ToArray();
        for (var i = 0; i < lines.Length; i++)
        {
            var sound = tts.Generate(lines[i], CancellationToken.None).SelectMany(f => f).ToArray();
            var slow = new byte[sound.Length * 2 / 3 * 2]; // de 24 para 16 kHz
            for (var n = 0; n < slow.Length / 2; n++)
            {
                var at = n * 3 / 2;
                var value = n % 2 == 0 ? sound[at] : (sound[at] + sound[Math.Min(at + 1, sound.Length - 1)]) / 2;
                BitConverter.TryWriteBytes(slow.AsSpan(n * 2), (short)(Math.Clamp(value, -1, 1) * 32767));
            }
            File.WriteAllBytes(Path.Combine(folder, $"{i}.wav"), Pcm.ToWav(slow, 16000));
        }
        File.WriteAllLines(Path.Combine(folder, "frases.txt"), lines);
        return 0;
    }

    /// <summary>Palavras trocadas, faltando ou sobrando. Pontuação, maiúscula e "pra/para" não contam; acento conta.</summary>
    private static int Errors(string said, string heard)
    {
        var (a, b) = (Words(said), Words(heard));
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (diagonal, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    // Jeitos de escrever a mesma fala: não são erro de quem ouviu.
    private static readonly Dictionary<string, string> Same = new()
    {
        ["pra"] = "para", ["pro"] = "para o", ["tá"] = "está", ["tô"] = "estou", ["né"] = "não é", ["1"] = "um", ["2"] = "dois", ["3"] = "três", ["4"] = "quatro",
        ["5"] = "cinco", ["6"] = "seis", ["7"] = "sete", ["8"] = "oito", ["9"] = "nove", ["10"] = "dez",
    };

    private static string[] Words(string text) => Regex.Replace(Regex.Replace(text.ToLower(CultureInfo.GetCultureInfo("pt-BR")), @"[^\p{L}\p{N}]+", " "), @"\w+", m => Same.GetValueOrDefault(m.Value, m.Value))
        .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>--cut: imita a pausa no meio da frase, cortando no ponto mais silencioso perto do meio.</summary>
    private static float[][] Halves(float[] s)
    {
        const int window = 1600;
        var at = Enumerable.Range(s.Length * 35 / 100 / 160, s.Length * 35 / 100 / 160).Select(i => i * 160).MinBy(i => s.AsSpan(i, window).ToArray().Sum(x => x * x)) + window / 2;
        return [[.. s[..at], .. new float[3200]], [.. new float[3200], .. s[at..]]];
    }

    private static float[] ReadWav(byte[] wav) => Pcm.ToFloat(wav.AsSpan(44));

    private static async Task RecordAsync(string[] phrases, string folder, Func<float[], string[]> listen)
    {
        using var server = new HttpListener();
        server.Prefixes.Add(Address);
        server.Start();
        Console.WriteLine($"Abra {Address} e leia as frases. Clique em Terminei no fim.");
        for (var done = false; !done;)
        {
            var context = await server.GetContextAsync();
            var (request, response) = (context.Request, context.Response);
            var reply = "";
            response.ContentType = "application/json; charset=utf-8";
            // Outro site aberto no navegador não pode gravar nem encerrar.
            if (request.HttpMethod == "POST" && request.Headers["Origin"] != Address.TrimEnd('/')) response.StatusCode = 403;
            else if (request.HttpMethod == "GET" && request.Url!.AbsolutePath == "/")
            {
                response.ContentType = "text/html; charset=utf-8";
                reply = Page.Replace("__FRASES__", JsonSerializer.Serialize(phrases));
            }
            else if (request.HttpMethod == "POST" && request.Url!.AbsolutePath == "/fim") done = true;
            else if (request.HttpMethod == "POST" && int.TryParse(request.Url!.AbsolutePath.Trim('/'), out var i) && i >= 0 && i < phrases.Length && request.ContentLength64 is > 44 and < 3_000_000)
            {
                using var body = new MemoryStream();
                await request.InputStream.CopyToAsync(body);
                await File.WriteAllBytesAsync(Path.Combine(folder, $"{i}.wav"), body.ToArray());
                reply = JsonSerializer.Serialize(listen(ReadWav(body.ToArray())).Select(t => new { t, ok = Errors(phrases[i], t) == 0 }));
            }
            else response.StatusCode = 404;
            await response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(reply));
            response.Close();
        }
    }

    private const string Page = """
        <!doctype html><html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>Teste do ouvido</title>
        <style>
          body{margin:0;background:#070b10;color:#d9e6ee;font:18px/1.5 system-ui,sans-serif;display:grid;min-height:100vh;place-items:center}
          main{width:min(680px,90vw)} #n{color:#8fa6b5} #f{font-size:32px;line-height:1.3;margin:8px 0 24px}
          button{font:inherit;padding:12px 20px;margin:0 8px 8px 0;border:1px solid #2c4657;border-radius:6px;background:#0f1a23;color:inherit;cursor:pointer}
          button:focus-visible{outline:2px solid #5cd6e8} #g{background:#0e5b68;border-color:#0e5b68} #g.on{background:#a32638;border-color:#a32638}
          button:disabled{opacity:.45;cursor:default} #r p{margin:6px 0} small{color:#8fa6b5}
        </style>
        <main><div id="n"></div><div id="f"></div>
        <button id="g">Gravar</button><button id="p">Próxima</button><button id="v">Voltar</button><button id="t">Terminei</button>
        <div id="r" aria-live="polite"></div>
        <small>Fale do jeito que você fala com ela. A barra de espaço também grava e para. As gravações ficam só neste computador.</small></main>
        <script>
        const F=__FRASES__,$=i=>document.getElementById(i);let k=0,rec=null,done=new Set();
        const show=()=>{$('n').textContent=`Frase ${k+1} de ${F.length} · ${done.size} gravadas`;$('f').textContent=F[k];$('r').textContent='';$('v').disabled=!k;$('p').disabled=k==F.length-1};
        const line=t=>{const p=document.createElement('p');p.textContent=t;$('r').append(p)};
        async function start(){
          const m=await navigator.mediaDevices.getUserMedia({audio:{echoCancellation:true,noiseSuppression:true,autoGainControl:true,channelCount:1}});
          const c=new AudioContext({sampleRate:16000}),s=c.createMediaStreamSource(m),b=[];
          await c.audioWorklet.addModule(URL.createObjectURL(new Blob(["registerProcessor('r',class extends AudioWorkletProcessor{process(i){if(i[0][0])this.port.postMessage(i[0][0].slice());return true}})"],{type:'text/javascript'})));
          const w=new AudioWorkletNode(c,'r');w.port.onmessage=e=>b.push(e.data);s.connect(w);rec={m,c,b};$('g').textContent='Parar';$('g').className='on';$('r').textContent=''}
        async function stop(){
          const {m,c,b}=rec;rec=null;$('g').disabled=true;await new Promise(r=>setTimeout(r,250));m.getTracks().forEach(t=>t.stop());await c.close();
          const n=b.reduce((a,x)=>a+x.length,0),v=new DataView(new ArrayBuffer(44+2*n)),T=(o,s)=>[...s].forEach((h,i)=>v.setUint8(o+i,h.charCodeAt()));
          T(0,'RIFF');v.setUint32(4,36+2*n,true);T(8,'WAVEfmt ');v.setUint32(16,16,true);v.setUint16(20,1,true);v.setUint16(22,1,true);v.setUint32(24,16000,true);v.setUint32(28,32000,true);v.setUint16(32,2,true);v.setUint16(34,16,true);T(36,'data');v.setUint32(40,2*n,true);
          let o=44;for(const x of b)for(const y of x){v.setInt16(o,Math.max(-1,Math.min(1,y))*32767,true);o+=2}
          $('g').textContent='Gravar de novo';$('g').className='';
          try{const q=await fetch('/'+k,{method:'POST',body:v.buffer});if(!q.ok)throw 0;done.add(k);const a=await q.json();show();a.forEach((x,i)=>line(`${i?'Ouvido novo':'Ouvido atual'}: ${x.t||'(nada)'} ${x.ok?'✓':'✗'}`))}
          catch{line('Não consegui guardar. Grave de novo.')}
          $('g').disabled=false}
        const toggle=()=>rec?stop():start().catch(()=>line('Preciso da permissão do microfone.'));
        const go=d=>{if(!rec&&k+d>=0&&k+d<F.length){k+=d;$('g').textContent='Gravar';show()}};
        $('g').onclick=toggle;$('p').onclick=()=>go(1);$('v').onclick=()=>go(-1);
        $('t').onclick=async()=>{await fetch('/fim',{method:'POST'});document.querySelector('main').textContent='Pronto, obrigado. Pode fechar esta página.'};
        onkeydown=e=>{if(e.code=='Space'&&e.target.tagName!='BUTTON'&&!e.repeat){e.preventDefault();toggle()}};show();
        </script></html>
        """;
}
