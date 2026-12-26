using System.Text.Encodings.Web;
using System.Text.Json;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent.Pages;

/// <summary>O que roda dentro da página para cada ordem. É o mesmo código no celular e no computador.</summary>
public static class PageScript
{
    // O codificador padrão escapa <, > e aspas: o que a pessoa disse nunca vira código.
    public static string Build(PageOrder o) => $"({Body})({Q(o.Action)},{Q(o.Text)},{Q(o.Value)},{(o.Sure ? "true" : "false")})";
    private static string Q(string s) => JsonSerializer.Serialize(s, new JsonSerializerOptions { Encoder = JavaScriptEncoder.Default });

    /// <summary>Links que abririam outra janela abrem nesta. O Android já faz assim.</summary>
    public const string SameWindow = "window.open=u=>{if(u)location.href=new URL(u,location.href);return window};addEventListener('click',e=>{const a=e.composedPath().find(x=>x.tagName==='A');if(a&&a.target)a.target='_self'},true);";

    /// <summary>O que ela diz quando não deu. A página só devolve o código: se devolvesse a frase, um site falaria pela boca dela.</summary>
    public static readonly IReadOnlyDictionary<string, string> Failures = new Dictionary<string, string>
    {
        ["fim"] = "Já estou no fim da página.",
        ["comeco"] = "Já estou no começo da página.",
        ["nada"] = "Não achei nada para clicar nesta parte da página.",
        ["numero"] = "Esse número não está na tela.",
        ["qual"] = "Não achei isso na página. Coloquei números no que dá para clicar. Qual deles?",
        ["nao"] = "Não achei isso na página.",
        ["campo"] = "Não achei esse campo na página.",
        ["escrever"] = "Não achei onde escrever nesta página.",
        ["secreto"] = "Senha, código e cartão quem digita é você, na própria janela.",
        ["busca"] = "Não achei onde pesquisar nesta página.",
        ["lupa"] = "Não achei onde pesquisar nesta página.",
        ["texto"] = "Não achei texto para ler nesta página.",
        ["acabou"] = "Acabou o texto.",
        ["desconhecido"] = "Isso eu ainda não sei fazer na página.",
    };

    private const string Body = """
        function(action,text,value,sure){
          const N=s=>(s||'').normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLowerCase().replace(/[^a-z0-9]+/g,' ').trim();
          const out=o=>JSON.stringify(Object.assign({ok:true,text:'',url:location.href,next:0},o));
          const no=text=>out({ok:false,text}); // só um código de Failures
          const SEL='a[href],button,input,select,textarea,summary,label,[role=button],[role=link],[role=tab],[role=menuitem],[role=option],[role=checkbox],[role=radio],[role=switch],[role=searchbox],[role=textbox],[role=combobox],[onclick],[contenteditable=true],[contenteditable=""]';
          const rect=e=>e.getBoundingClientRect();
          const shown=e=>{const r=rect(e),s=getComputedStyle(e);return r.width>3&&r.height>3&&s.visibility!=='hidden'&&!e.disabled&&e.type!=='hidden'};
          const inView=e=>{const r=rect(e);return r.bottom>4&&r.right>4&&r.top<innerHeight-4&&r.left<innerWidth-4};
          const onTop=e=>{const r=rect(e),x=Math.min(innerWidth-2,Math.max(1,r.left+r.width/2)),y=Math.min(innerHeight-2,Math.max(1,r.top+r.height/2));let h=document.elementFromPoint(x,y);while(h&&h.shadowRoot&&h.shadowRoot.elementFromPoint(x,y)&&h.shadowRoot.elementFromPoint(x,y)!==h)h=h.shadowRoot.elementFromPoint(x,y);return !h||h===e||e.contains(h)||h.contains(e)};
          const every=sel=>{const f=[];const go=root=>{for(const e of root.querySelectorAll('*')){if(e.matches(sel))f.push(e);if(e.shadowRoot)go(e.shadowRoot)}};go(document);return f.filter(shown)};
          const writes=e=>e.isContentEditable||e.tagName==='TEXTAREA'||e.tagName==='INPUT'&&!/^(button|submit|reset|checkbox|radio|file|image|range|color|hidden)$/.test(e.type);
          const labelled=e=>(e.labels&&e.labels[0]?e.labels[0].innerText:'')||(e.getAttribute('aria-labelledby')||'').split(' ').map(i=>i&&document.getElementById(i)?.innerText||'').join(' ');
          const name=e=>{const l=e.getAttribute('aria-label')||'';if(writes(e))return [l,labelled(e),e.placeholder,e.title,e.name].filter(Boolean).join(' ');
            return (e.innerText||'').trim()||l||(e.type==='submit'||e.type==='button'?e.value:'')||e.title||[...e.querySelectorAll('img[alt],svg[aria-label],[title]')].map(i=>i.alt||i.getAttribute('aria-label')||i.title).join(' ')||''};
          const badges=document.getElementById('sexta-numeros');if(badges)badges.remove();
          const secret=e=>e.type==='password'||/^cc-|one-time-code|password/.test(e.autocomplete||'')||/\b(senha|password|passwd|cvv|cvc|token|codigo de seguranca|cartao|numero do cartao|card number)\b/.test(N(name(e)+' '+(e.id||'')));
          const glow=e=>{const b=e.style.outline;e.style.outline='3px solid #00d5ff';setTimeout(()=>{e.style.outline=b},1200)};
          const words=s=>N(s).split(' ').filter(w=>w&&!/^(o|a|os|as|um|uma|de|do|da|dos|das|no|na|em|e|que|com|para|pra|botao|link)$/.test(w));
          const score=(q,n)=>{if(!n)return 0;const a=words(q),b=words(n),j=a.join(' '),k=b.join(' ');if(!a.length)return 0;
            if(j===k)return 100;if((k+' ').startsWith(j+' '))return 80;if((' '+k+' ').includes(' '+j+' '))return 65;
            const hit=a.filter(w=>b.some(x=>x===w||w.length>3&&(x.startsWith(w)||w.startsWith(x)&&x.length>3))).length/a.length;return hit===1?50:a.length>2&&hit>=0.6?25:0};
          const best=(list,q)=>{let top=null,most=0;for(const e of list){const n=name(e),s=score(q,n);if(!s)continue;const t=s+(inView(e)?12:0)-Math.min(10,n.length/40);if(t>most){most=t;top=e}}return top};
          const typeIn=(e,v)=>{e.focus();if(e.isContentEditable){document.execCommand('selectAll');document.execCommand('insertText',false,v);return}
            const p=e.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:HTMLInputElement.prototype;Object.getOwnPropertyDescriptor(p,'value').set.call(e,v);
            e.dispatchEvent(new InputEvent('input',{bubbles:true,data:v}));e.dispatchEvent(new Event('change',{bubbles:true}))};
          const enter=e=>{const k={key:'Enter',code:'Enter',keyCode:13,which:13,bubbles:true,cancelable:true};const go=e.dispatchEvent(new KeyboardEvent('keydown',k));e.dispatchEvent(new KeyboardEvent('keypress',k));e.dispatchEvent(new KeyboardEvent('keyup',k));
            const before=location.href;setTimeout(()=>{if(go&&e.form&&location.href===before)try{e.form.requestSubmit()}catch{e.form.submit()}},250)};
          const scroller=()=>{let e=document.elementFromPoint(innerWidth/2,innerHeight/2);while(e&&e!==document.body&&e!==document.documentElement){if(e.scrollHeight>e.clientHeight+60&&/auto|scroll/.test(getComputedStyle(e).overflowY))return e;e=e.parentElement||e.getRootNode().host}return document.scrollingElement||document.documentElement};
          const clickable=()=>{const f=[];for(const e of every(SEL)){if(!inView(e)||!onTop(e)||e.tagName==='LABEL'&&e.control)continue;if(f.some(o=>o.contains(e)&&!writes(e)))continue;if(!name(e).trim()&&!writes(e))continue;f.push(e);if(f.length>=60)break}return f};
          const number=()=>{const list=clickable();window.__sexta=list;const box=document.createElement('div');box.id='sexta-numeros';box.style.cssText='position:fixed;inset:0;pointer-events:none;z-index:2147483647';
            list.forEach((e,i)=>{const r=rect(e),b=document.createElement('span');b.textContent=i+1;b.style.cssText=`position:absolute;left:${Math.max(0,r.left)}px;top:${Math.max(0,r.top)}px;background:#ffd400;color:#000;font:bold 13px/1.35 sans-serif;padding:0 5px;border-radius:4px;border:1px solid #000`;box.appendChild(b)});
            document.documentElement.appendChild(box);addEventListener("scroll",()=>box.remove(),{once:true,passive:true});return list.length};
          const RISK=/\b(comprar|compre|compra|pagar|pague|pagamento|pix|transferir|transferencia|finalizar|fechar pedido|confirmar|confirmo|assinar|assine|enviar|publicar|postar|tweetar|excluir|apagar|deletar|remover|cancelar assinatura|encerrar conta|sacar|apostar|contratar|buy|pay|checkout|place order|subscribe|send|publish|delete|remove)\b/;
          const press=e=>{const n=name(e).trim().replace(/\s+/g,' ').slice(0,80);
            if(!sure&&!writes(e)&&RISK.test(N(n))&&(n.length<40||e.tagName==='BUTTON'||e.type==='submit'))return out({ok:false,ask:n});
            e.removeAttribute('target');e.scrollIntoView({block:'center'});glow(e);
            if(writes(e)||e.tagName==='SELECT')e.focus();else setTimeout(()=>e.click(),120);return out({})};
          const field=q=>{const f=every('input,textarea,[contenteditable=true],[contenteditable=""],[role=textbox],[role=searchbox],[role=combobox]').filter(writes);
            if(q)return best(f,q);const on=document.activeElement;if(on&&f.includes(on))return on;return f.filter(inView)[0]||f[0]};
          switch(action){
            case 'descer':case 'subir':{const s=scroller(),was=s.scrollTop,by=(s===document.scrollingElement?innerHeight:s.clientHeight)*(text==='pouco'?0.35:0.8);
              if(action==='descer'?was+(s===document.scrollingElement?innerHeight:s.clientHeight)>=s.scrollHeight-4:was<=2)return no(action==='descer'?'fim':'comeco');
              s.scrollBy({top:action==='descer'?by:-by,behavior:'smooth'});return out({})}
            case 'topo':scroller().scrollTo({top:0,behavior:'smooth'});return out({});
            case 'fim':{const s=scroller();s.scrollTo({top:s.scrollHeight,behavior:'smooth'});return out({})}
            case 'avancar':setTimeout(()=>history.forward(),30);return out({});
            case 'recarregar':setTimeout(()=>location.reload(),30);return out({});
            case 'numerar':return number()?out({}):no('nada');
            case 'clicar':{
              if(/^\d{1,2}$/.test(text)&&window.__sexta){const e=window.__sexta[text-1];return e&&e.isConnected?press(e):no('numero')}
              if(/^#\d$/.test(text)){ // "abre o segundo vídeo": os links com cara de título, na ordem da página
                const seen=new Set(),list=every('a[href]').filter(a=>(a.querySelector('h1,h2,h3,h4')||a.closest('h1,h2,h3,h4')||a.id==='video-title')&&name(a).length>8&&!a.closest('header,nav,footer,[role=banner],[role=navigation]')&&!/^\/?$/.test(new URL(a.href,location.href).pathname+new URL(a.href,location.href).search)&&!seen.has(a.href)&&seen.add(a.href)&&rect(a).bottom>0);
                const e=list[text[1]-1];return e?press(e):no('nao')}
              const e=value==='link'&&best(every('a[href]'),text)||best(every(SEL),text);if(e)return press(e.tagName==='LABEL'&&e.control&&writes(e.control)?e.control:e);
              return number()?no('qual'):no('nao')}
            case 'escrever':{const e=field(value);if(!e)return no(value?'campo':'escrever');
              if(secret(e))return no('secreto');e.scrollIntoView({block:'center'});glow(e);typeIn(e,text);return out({})}
            case 'pesquisar':{const f=field()&&every('input,textarea,[role=searchbox],[role=combobox]').filter(writes);
              const e=f&&(f.find(x=>x.type==='search'||x.getAttribute('role')==='searchbox')||f.find(x=>/\b(q|s|k|busca|buscar|pesquisa|pesquisar|procurar|procure|search|query|termo|keyword|search query|o que voce procura|digite)\b/.test(N(name(x)+' '+x.id)))||f.find(x=>x.type==='text'&&x.form&&/search|busca|pesquis/i.test((x.form.action||'')+(x.form.getAttribute('role')||'')+(x.form.className||''))));
              if(!e||secret(e)){
                // A busca costuma ficar atrás de uma lupa: abre, e quem pediu tenta de novo.
                const lens=value?null:every('a[href],button,summary,label,[role=button]').filter(b=>/^(abrir |mostrar |open )?(busca|buscar|pesquisa|pesquisar|procurar|search)\b/.test(N(name(b)))&&name(b).length<40).sort((a,b)=>inView(b)-inView(a))[0];
                if(!lens)return no('busca');lens.click();return no('lupa')}glow(e);typeIn(e,text);enter(e);setTimeout(()=>e.blur(),500);return out({})}
            case 'ler':{const from=+text||0;const size=e=>e.textContent.length;const arts=[...document.querySelectorAll('article')].sort((a,b)=>size(b)-size(a));
              const main=arts[0]&&size(arts[0])>600?arts[0]:document.querySelector('main,[role=main]')||document.body;
              const lines=main.innerText.split('\n').map(l=>l.replace(/\s+/g,' ').trim()).filter((l,i,a)=>l.length>=35&&l.split(' ').length>=6&&a.indexOf(l)===i);
              const body=lines.join('\n');if(!body)return no('texto');if(from>=body.length)return no('acabou');
              let end=Math.min(body.length,from+700);if(end<body.length){const p=Math.max(body.lastIndexOf('. ',end),body.lastIndexOf('\n',end));if(p>from+200)end=p+1}
              return out({text:body.slice(from,end).trim(),next:end<body.length?end:0})}
          }
          return no('desconhecido');
        }
        """;
}
