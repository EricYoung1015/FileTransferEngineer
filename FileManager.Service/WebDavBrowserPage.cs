using System.Globalization;
using System.Net;
using System.Text;

namespace FileManager.Service;

/// <summary>Self-contained browser UI for the on-device WebDAV server.</summary>
internal static class WebDavBrowserPage
{
    public static byte[] Render(string relativePath, string directoryPath)
    {
        var entries = new DirectoryInfo(directoryPath).EnumerateFileSystemInfos()
            .Where(item => (item.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderBy(item => item is not DirectoryInfo)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var title = relativePath.Length == 0 ? "全部文件" : relativePath[(relativePath.LastIndexOf('/') + 1)..];
        var html = new StringBuilder(TemplateBeforeItems);
        html.Append("<title>").Append(E(title)).Append("</title></head><body>");
        html.Append("<header class=\"topbar\"><div class=\"topinner\"><div class=\"brand\"><div class=\"logo\">")
            .Append(FolderIcon("logo-svg"))
            .Append("</div><div><h1>我的手机</h1><p>文件传输工程师 · Wi-Fi 文件共享</p></div></div>")
            .Append("<button class=\"primary\" id=\"uploadButton\" type=\"button\">上传文件")
            .Append("</button><input id=\"fileInput\" type=\"file\" multiple hidden></div></header>");

        html.Append("<main><section class=\"pathbar\"><div class=\"breadcrumbs\">");
        if (relativePath.Length > 0)
        {
            html.Append("<button class=\"back\" type=\"button\" aria-label=\"返回上级\" onclick=\"location.href=document.body.dataset.parent\">›</button>");
        }
        html.Append("<a href=\"/\">").Append(relativePath.Length == 0 ? "全部文件" : "全部文件").Append("</a>");
        var pathBuilder = new StringBuilder();
        foreach (var segment in relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            pathBuilder.Append('/').Append(Uri.EscapeDataString(segment)).Append('/');
            html.Append("<span>/</span><a href=\"").Append(pathBuilder).Append("\">")
                .Append(E(segment)).Append("</a>");
        }
        var encodedRelative = string.Join("/", relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        var currentHref = relativePath.Length == 0 ? "/" : "/" + encodedRelative + "/";
        var parentHref = "/";
        if (relativePath.Length > 0)
        {
            var parent = relativePath.Contains('/') ? relativePath[..relativePath.LastIndexOf('/')] : string.Empty;
            parentHref = parent.Length == 0 ? "/" : "/" + string.Join("/", parent.Split('/').Select(Uri.EscapeDataString)) + "/";
        }
        html.Append("</div><div class=\"pathTools\"><button type=\"button\" id=\"newFolder\" title=\"新建文件夹\">新建文件夹</button>")
            .Append("<button type=\"button\" id=\"refresh\" title=\"刷新\">刷新</button></div></section>");
        html.Append("<section class=\"toolbar\"><label class=\"selectAll\"><input type=\"checkbox\" id=\"selectAll\"> 全选</label>")
            .Append("<button class=\"selectionAction\" id=\"compressSelected\" type=\"button\" hidden>压缩所选</button>")
            .Append("<button class=\"dangerSelection\" id=\"deleteSelected\" type=\"button\" hidden>删除所选</button>")
            .Append("<div class=\"sorters\"><button type=\"button\" data-sort=\"name\">名称 ↓</button>")
            .Append("<button type=\"button\" data-sort=\"date\">日期</button><button type=\"button\" data-sort=\"size\">大小</button></div>")
            .Append("<div class=\"views\"><button type=\"button\" id=\"gridView\" class=\"active\" title=\"网格视图\">▦</button>")
            .Append("<button type=\"button\" id=\"listView\" title=\"列表视图\">☷</button></div></section>");
        html.Append("<section class=\"files grid\" id=\"files\">");
        foreach (var entry in entries)
        {
            AppendItem(html, entry, relativePath, currentHref);
        }
        if (entries.Length == 0)
        {
            html.Append("<div class=\"empty\"><div class=\"emptyFolder\">").Append(FolderIcon("empty-svg"))
                .Append("</div><h3>这个文件夹是空的</h3><p>点击右上角“上传文件”，或把文件拖到这里。</p></div>");
        }
        html.Append("</section></main>");
        html.Append("<div class=\"dropHint\" id=\"dropHint\">松开即可上传到当前文件夹</div>");
        html.Append("<div class=\"modal\" id=\"modal\" hidden><div class=\"dialog\"><div class=\"spinner\"></div><h3 id=\"modalTitle\">正在处理</h3><p id=\"modalText\"></p><div class=\"progress\"><i id=\"progressBar\"></i></div><button class=\"dialogButton secondary\" id=\"cancelOperation\" type=\"button\">取消</button></div></div>")
            .Append("<div class=\"modal\" id=\"editDialog\" hidden><form class=\"dialog formDialog\" id=\"editForm\"><h3 id=\"editTitle\">重命名</h3><input id=\"editInput\" autocomplete=\"off\" maxlength=\"255\"><p class=\"formHint\" id=\"editHint\"></p><p class=\"formError\" id=\"editError\"></p><div class=\"dialogActions\"><button class=\"dialogButton secondary\" id=\"editCancel\" type=\"button\">取消</button><button class=\"dialogButton\" type=\"submit\">确定</button></div></form></div>")
            .Append("<div class=\"modal\" id=\"infoDialog\" hidden><div class=\"dialog infoDialog\"><h3>文件信息</h3><dl id=\"infoList\"></dl><p id=\"infoPartial\"></p><button class=\"dialogButton\" id=\"infoClose\" type=\"button\">关闭</button></div></div>");
        html.Append("<div class=\"toast\" id=\"toast\" hidden></div>");
        html.Append(TemplateAfterItems.Replace("__CURRENT_HREF__", currentHref).Replace("__PARENT_HREF__", parentHref));
        return Encoding.UTF8.GetBytes(html.ToString());
    }

    private static void AppendItem(StringBuilder html, FileSystemInfo entry, string relativePath, string currentHref)
    {
        var directory = entry is DirectoryInfo;
        var isPinnedInbox = directory &&
                            relativePath.Length == 0 &&
                            string.Equals(
                                entry.Name,
                                IncomingFileImportService.InboxDirectoryName,
                                StringComparison.OrdinalIgnoreCase);
        var size = directory ? 0 : ((FileInfo)entry).Length;
        var modified = entry.LastWriteTimeUtc;
        var href = currentHref + Uri.EscapeDataString(entry.Name) + (directory ? "/" : string.Empty);
        var itemPath = relativePath.Length == 0 ? entry.Name : relativePath + "/" + entry.Name;
        var kind = directory ? "folder" : FileKind(entry.Extension);
        var detail = directory
            ? $"{CountChildren(entry.FullName)} 个项目"
            : FormatSize(size);
        var date = modified.ToLocalTime().ToString(relativePath.Length == 0 ? "yyyy-MM-dd HH:mm" : "MM-dd HH:mm", CultureInfo.InvariantCulture);
        html.Append("<article class=\"item\" data-name=\"").Append(E(entry.Name.ToLowerInvariant()))
            .Append("\" data-date=\"").Append(modified.Ticks).Append("\" data-size=\"").Append(size)
            .Append("\" data-kind=\"").Append(kind).Append("\" data-protected=\"")
            .Append(isPinnedInbox ? "true" : "false").Append("\" data-path=\"").Append(E(itemPath)).Append("\">");
        if (!isPinnedInbox)
        {
            html.Append("<label class=\"check\"><input type=\"checkbox\" class=\"pick\"></label>");
        }

        html.Append("<a class=\"itemLink\" href=\"").Append(href).Append("\" ").Append(directory ? string.Empty : "target=\"_blank\"")
            .Append("><div class=\"icon ").Append(kind).Append("\">").Append(directory ? FolderIcon("card-folder") : FileIcon(entry.Extension))
            .Append("</div><div class=\"info\"><div class=\"name\">").Append(E(entry.Name)).Append("</div><div class=\"detail\">")
            .Append(E(directory ? detail : $"{detail} · {date}")).Append("</div></div></a>");
        if (!isPinnedInbox)
        {
            html.Append("<button class=\"more\" type=\"button\" aria-label=\"更多操作\">•••</button>")
                .Append("<div class=\"itemMenu\" hidden>");
            if (directory)
            {
                html.Append("<button type=\"button\" class=\"openFolder\">打开</button>");
            }
            else
            {
                html.Append("<a href=\"").Append(href).Append("\" download>下载</a>");
            }
            html.Append("<button type=\"button\" class=\"renameOne\">重命名</button>")
                .Append("<button type=\"button\" class=\"compressOne\">压缩</button>");
            if (!directory && LocalFileService.CanExtractArchive(entry.Name))
            {
                html.Append("<button type=\"button\" class=\"extractOne\">解压</button>");
            }
            html.Append("<button type=\"button\" class=\"infoOne\">文件信息</button>")
                .Append("<button type=\"button\" class=\"deleteOne dangerText\">删除</button></div>");
        }
        html.Append("</article>");
    }

    private static int CountChildren(string path)
    {
        try { return Directory.EnumerateFileSystemEntries(path).Count(); }
        catch { return 0; }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    private static string FileKind(string extension) => extension.ToLowerInvariant() switch
    {
        ".doc" or ".docx" => "word",
        ".xls" or ".xlsx" or ".csv" => "excel",
        ".ppt" or ".pptx" => "ppt",
        ".pdf" => "pdf",
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" or ".svg" => "image",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => "video",
        ".mp3" or ".wav" or ".flac" or ".aac" => "audio",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "archive",
        ".txt" or ".md" or ".log" => "text",
        ".cs" or ".js" or ".ts" or ".html" or ".css" or ".json" or ".xml" => "code",
        _ => "generic"
    };

    private static string FileIcon(string extension)
    {
        var label = string.IsNullOrWhiteSpace(extension) ? "FILE" : extension.TrimStart('.').ToUpperInvariant();
        if (label.Length > 4) label = label[..4];
        return $"<span class=\"fileBadge\">{E(label)}</span>";
    }

    private static string FolderIcon(string cssClass) =>
        $"<svg class=\"{cssClass}\" viewBox=\"0 0 64 52\" aria-hidden=\"true\"><path fill=\"#55b7f5\" d=\"M4 8a6 6 0 0 1 6-6h15l7 7h22a6 6 0 0 1 6 6v29a6 6 0 0 1-6 6H10a6 6 0 0 1-6-6z\"/><path fill=\"#77caf7\" d=\"M4 16h56v28a6 6 0 0 1-6 6H10a6 6 0 0 1-6-6z\"/></svg>";

    private static string E(string value) => WebUtility.HtmlEncode(value);

    private const string TemplateBeforeItems = """
        <!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <style>
        :root{--blue:#087df5;--ink:#14171c;--muted:#7a828e;--line:#e8ebf0;--soft:#f5f7fa;--danger:#d93025}
        *{box-sizing:border-box}body{margin:0;background:#f7f9fc;color:var(--ink);font-family:-apple-system,BlinkMacSystemFont,"Segoe UI","Microsoft YaHei",sans-serif}
        button{font:inherit}.topbar{height:118px;background:#fff;border-bottom:1px solid #edf0f4}.topinner,main{max-width:1280px;margin:auto;padding:0 32px}
        .topinner{height:100%;display:flex;align-items:center;justify-content:space-between}.brand{display:flex;align-items:center;gap:14px}.logo{width:46px;height:46px;border-radius:13px;background:#eaf4ff;display:grid;place-items:center}.logo svg{width:30px}
        h1{font-size:23px;margin:0 0 3px}.brand p{margin:0;color:var(--muted);font-size:13px}.primary{border:0;border-radius:9px;background:var(--blue);color:#fff;padding:11px 26px;font-weight:650;cursor:pointer;box-shadow:0 2px 5px #087df533}.primary:hover{background:#006fe0}
        main{padding-top:22px;padding-bottom:70px}.pathbar{display:flex;align-items:center;justify-content:space-between;gap:16px;min-height:44px}.breadcrumbs{display:flex;align-items:center;gap:5px;min-width:0;color:#59616d;font-size:14px}.breadcrumbs a{color:inherit;text-decoration:none;white-space:nowrap;padding:5px}.breadcrumbs a:last-child{color:var(--ink);font-weight:600}.back{border:0;background:transparent;font-size:28px;line-height:1;color:#89909a;cursor:pointer;padding:2px 8px}
        .pathTools{display:flex;gap:7px}.pathTools button,.sorters button,.views button{border:1px solid transparent;background:transparent;color:#68717d;border-radius:8px;padding:8px 11px;cursor:pointer;font-size:13px}.pathTools button:hover,.sorters button:hover,.views button:hover{background:#eaf2fc;color:var(--blue)}
        .toolbar{min-height:52px;display:flex;align-items:center;border-bottom:1px solid var(--line);margin-top:7px;color:#65707d;font-size:13px;flex-wrap:wrap}.selectAll{display:flex;align-items:center;gap:7px;cursor:pointer;min-width:78px}.sorters{display:flex;margin:auto}.views{display:flex;border-left:1px solid var(--line);padding-left:8px}.views button.active{color:var(--blue);background:#edf5ff}.dangerSelection,.selectionAction{border:0;background:#fff0ef;color:var(--danger);border-radius:7px;padding:7px 12px;margin-left:8px;cursor:pointer}.selectionAction{background:#eaf4ff;color:var(--blue)}
        input[type=checkbox]{width:17px;height:17px;accent-color:var(--blue);cursor:pointer}.files.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(176px,1fr));gap:16px;padding-top:24px}.item{position:relative;min-height:184px;border:1px solid transparent;border-radius:14px;background:#fff;display:flex;flex-direction:column;align-items:center;justify-content:center;padding:25px 14px 17px;transition:.16s;box-shadow:0 1px 2px #1822300b}
        .item:hover{border-color:#dce5f0;box-shadow:0 7px 24px #21385215;transform:translateY(-1px)}.check{position:absolute;left:11px;top:11px;opacity:0;transition:.12s}.item:hover .check,.item.selected .check,.item:has(.pick:checked) .check{opacity:1}.itemLink{display:flex;align-items:center;flex-direction:column;text-decoration:none;color:inherit;width:100%;min-width:0}.icon{width:72px;height:72px;display:grid;place-items:center;position:relative}.card-folder{width:66px;height:54px}.fileBadge{width:54px;height:66px;border-radius:8px 8px 10px 10px;background:#9aa4b2;color:#fff;display:grid;place-items:center;font-size:11px;font-weight:800;box-shadow:inset 0 -7px #00000012;position:relative}.fileBadge:before{content:"";position:absolute;right:0;top:0;border-style:solid;border-width:0 15px 15px 0;border-color:transparent #f7f9fc transparent transparent}
        .word .fileBadge{background:#4285f4}.excel .fileBadge{background:#21a366}.ppt .fileBadge{background:#f45135}.pdf .fileBadge{background:#e9483d}.image .fileBadge{background:#9c5de5}.video .fileBadge{background:#e55381}.audio .fileBadge{background:#ef8b2c}.archive .fileBadge{background:#e2aa35}.text .fileBadge{background:#66788c}.code .fileBadge{background:#5e6ad2}
        .info{text-align:center;width:100%;margin-top:5px}.name{font-size:14px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}.detail{font-size:12px;color:#9097a2;margin-top:5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}.more{position:absolute;right:10px;bottom:9px;border:0;background:transparent;color:#7b8490;font-weight:800;letter-spacing:1px;cursor:pointer;padding:4px 7px;border-radius:6px}.more:hover{background:#eef2f7}.itemMenu{position:absolute;right:8px;bottom:38px;background:#fff;border:1px solid var(--line);border-radius:10px;box-shadow:0 10px 30px #17243a26;padding:5px;z-index:5;min-width:112px}
        .itemMenu a,.itemMenu button{display:block;width:100%;text-align:left;border:0;background:transparent;padding:8px 10px;border-radius:6px;text-decoration:none;color:var(--ink);font-size:13px;cursor:pointer}.itemMenu a:hover,.itemMenu button:hover{background:#f2f5f9}.dangerText{color:var(--danger)!important}.itemMenu{max-height:300px;overflow:auto}
        .files.list{display:block;background:#fff;border:1px solid var(--line);border-radius:12px;margin-top:18px;padding:5px 10px}.files.list .item{min-height:64px;flex-direction:row;justify-content:flex-start;padding:8px 46px 8px 46px;box-shadow:none;border-radius:9px}.files.list .item:hover{transform:none;box-shadow:none;background:#f5f8fc}.files.list .check{left:13px;top:23px;opacity:1}.files.list .itemLink{flex-direction:row;text-align:left;gap:12px}.files.list .icon{width:38px;height:38px;flex:none}.files.list .card-folder{width:36px;height:30px}.files.list .fileBadge{width:31px;height:37px;font-size:8px;border-radius:5px}.files.list .fileBadge:before{border-width:0 9px 9px 0}.files.list .info{text-align:left;margin:0}.files.list .more{top:17px;bottom:auto}.files.list .itemMenu{top:46px;bottom:auto}
        .empty{grid-column:1/-1;text-align:center;padding:75px 20px;color:#818a96}.emptyFolder svg{width:78px}.empty h3{margin:16px 0 6px;color:#3b4450}.dropHint{position:fixed;inset:18px;background:#e8f4ffeb;border:3px dashed var(--blue);border-radius:20px;display:none;align-items:center;justify-content:center;color:var(--blue);font-size:24px;font-weight:700;z-index:20}.dragging .dropHint{display:flex}
        .modal{position:fixed;inset:0;background:#1d2b3d66;display:grid;place-items:center;z-index:30}.dialog{background:#fff;border-radius:16px;padding:28px 42px;text-align:center;min-width:270px;max-width:min(480px,calc(100vw - 32px));box-shadow:0 20px 60px #17243a33}.dialog h3{margin:12px 0 5px}.dialog p{margin:0;color:var(--muted);font-size:13px}.spinner{width:34px;height:34px;border:3px solid #dcecff;border-top-color:var(--blue);border-radius:50%;margin:auto;animation:spin .8s linear infinite}@keyframes spin{to{transform:rotate(360deg)}}.progress{height:5px;background:#e7edf5;border-radius:5px;margin:16px 0;overflow:hidden}.progress i{display:block;height:100%;width:35%;background:var(--blue);border-radius:5px;animation:progressMove 1.4s ease-in-out infinite}@keyframes progressMove{0%{transform:translateX(-110%)}100%{transform:translateX(310%)}}.formDialog{text-align:left;width:360px}.formDialog h3{margin-top:0}.formDialog input{width:100%;padding:11px 12px;border:1px solid #cfd7e2;border-radius:8px;font:inherit}.formHint{min-height:18px;color:#9a6400!important;margin-top:6px!important}.formError{min-height:20px;color:var(--danger)!important;margin-top:6px!important}.dialogActions{display:flex;justify-content:flex-end;gap:8px;margin-top:12px}.dialogButton{border:0;border-radius:8px;background:var(--blue);color:#fff;padding:9px 18px;cursor:pointer;margin-top:12px}.dialogButton.secondary{background:#eef2f7;color:#4f5966}.infoDialog{text-align:left;width:420px}.infoDialog dl{display:grid;grid-template-columns:78px 1fr;gap:9px 12px;font-size:14px}.infoDialog dt{color:var(--muted)}.infoDialog dd{margin:0;overflow-wrap:anywhere}.infoDialog #infoPartial{color:#a15c00}.toast{position:fixed;left:50%;bottom:26px;transform:translateX(-50%);background:#19212c;color:#fff;padding:11px 20px;border-radius:9px;z-index:40;box-shadow:0 8px 25px #0003}.toast.error{background:#b3261e}
        [hidden]{display:none!important}@media(max-width:640px){.topinner,main{padding-left:15px;padding-right:15px}.topbar{height:92px}.brand p{display:none}.primary{padding:10px 15px}.sorters button{padding:7px 6px}.files.grid{grid-template-columns:repeat(2,1fr);gap:9px}.pathTools button{font-size:0}.pathTools button:first-child:after{content:"＋";font-size:20px}.pathTools button:last-child:after{content:"↻";font-size:20px}}
        </style></head><body>
        """;

    private const string TemplateAfterItems = """
        <script>
        const files=document.getElementById('files'), fileInput=document.getElementById('fileInput'), modal=document.getElementById('modal'), toast=document.getElementById('toast'), editDialog=document.getElementById('editDialog'), infoDialog=document.getElementById('infoDialog');
        document.body.dataset.parent='__PARENT_HREF__';
        function currentUrl(name,dir){return new URL(encodeURIComponent(name)+(dir?'/':''),location.href)}
        function showToast(text,error=false){toast.textContent=text;toast.className='toast'+(error?' error':'');toast.hidden=false;setTimeout(()=>toast.hidden=true,3200)}
        function setBusy(title,text,cancellable=false){document.getElementById('modalTitle').textContent=title;document.getElementById('modalText').textContent=text||'';document.getElementById('cancelOperation').hidden=!cancellable;document.getElementById('progressBar').parentElement.hidden=!cancellable;modal.hidden=false}
        function stopBusy(){modal.hidden=true}
        async function upload(list){if(!list.length)return;setBusy('正在上传','准备中…');try{let i=0;for(const file of list){i++;setBusy('正在上传 '+i+' / '+list.length,file.name);const r=await fetch(currentUrl(file.name,false),{method:'PUT',body:file});if(!r.ok)throw new Error(r.status===401?'请刷新页面后重新登录':'上传失败：'+file.name)}location.reload()}catch(e){stopBusy();showToast(e.message,true)}}
        document.getElementById('uploadButton').onclick=()=>fileInput.click();fileInput.onchange=()=>upload([...fileInput.files]);
        document.getElementById('newFolder').onclick=async()=>{const name=prompt('文件夹名称');if(!name)return;if(/[\\/]/.test(name)){showToast('名称不能包含斜杠',true);return}setBusy('正在新建文件夹',name);try{const r=await fetch(currentUrl(name,true),{method:'MKCOL'});if(!r.ok)throw new Error('新建文件夹失败');location.reload()}catch(e){stopBusy();showToast(e.message,true)}};
        document.getElementById('refresh').onclick=()=>location.reload();
        async function api(path,body,method='POST'){const r=await fetch(path,{method,headers:{'Content-Type':'application/json','X-FTE-Request':'1'},body:body===undefined?undefined:JSON.stringify(body)});let data={};try{data=await r.json()}catch{}if(!r.ok)throw new Error(data.error||'操作未完成，请稍后重试。');return data}
        let activeOperation=null;
        async function startOperation(kind,payload,title){setBusy(title,'正在准备…',true);try{const job=await api('/_fte/api/'+kind,payload);activeOperation=job.id;sessionStorage.setItem('fte-operation',job.id);await monitorOperation(job)}catch(e){stopBusy();showToast(e.message,true)}}
        async function monitorOperation(job){if(typeof job==='string')job=await api('/_fte/api/operations/'+job,undefined,'GET');if(!activeOperation)activeOperation=job.id;setBusy(job.kind==='compress'?'正在压缩':'正在解压',job.message,true);if(job.state==='succeeded'){sessionStorage.removeItem('fte-operation');activeOperation=null;location.reload();return}if(job.state==='failed'||job.state==='cancelled'){sessionStorage.removeItem('fte-operation');activeOperation=null;stopBusy();showToast(job.message,job.state==='failed');return}setTimeout(async()=>{try{const next=await api('/_fte/api/operations/'+job.id,undefined,'GET');if(activeOperation===job.id)monitorOperation(next)}catch(e){activeOperation=null;sessionStorage.removeItem('fte-operation');stopBusy();showToast(e.message,true)}},350)}
        document.getElementById('cancelOperation').onclick=async()=>{if(!activeOperation)return;try{await api('/_fte/api/operations/'+activeOperation,undefined,'DELETE');showToast('正在取消操作…')}catch(e){showToast(e.message,true)}};
        const savedOperation=sessionStorage.getItem('fte-operation');if(savedOperation){activeOperation=savedOperation;monitorOperation(savedOperation).catch(()=>{sessionStorage.removeItem('fte-operation');activeOperation=null})}
        let editAction=null;
        function extension(name){const dot=name.lastIndexOf('.');return dot>0?name.slice(dot):''}
        function openRename(el){document.getElementById('editTitle').textContent='重命名';const input=document.getElementById('editInput'),original=el.querySelector('.name').textContent,hint=document.getElementById('editHint');input.value=original;document.getElementById('editError').textContent='';const updateHint=()=>{const before=extension(original),after=extension(input.value.trim());hint.textContent=el.dataset.kind!=='folder'&&before.toLowerCase()!==after.toLowerCase()?'扩展名将从“'+before+'”改为“'+after+'”，文件打开方式可能改变。':''};input.oninput=updateHint;updateHint();editDialog.hidden=false;editAction=async()=>{const value=input.value;if(!value.trim())throw new Error('名称不能为空。');await api('/_fte/api/rename',{path:el.dataset.path,newName:value});location.reload()};setTimeout(()=>{input.focus();input.select()},0)}
        document.getElementById('editCancel').onclick=()=>editDialog.hidden=true;
        document.getElementById('editForm').onsubmit=async e=>{e.preventDefault();if(!editAction)return;try{await editAction()}catch(error){document.getElementById('editError').textContent=error.message}};
        function formatBytes(n){if(!Number.isFinite(n))return'';const u=['B','KB','MB','GB','TB'];let i=0;while(n>=1024&&i<u.length-1){n/=1024;i++}return i===0?n+' B':n.toFixed(1)+' '+u[i]}
        async function showInfo(el){setBusy('正在读取文件信息','请稍候…');try{const x=await api('/_fte/api/info',{path:el.dataset.path});stopBusy();const list=document.getElementById('infoList');list.replaceChildren();const rows=[['名称',x.name],['位置','/'+x.relativePath],['类型',x.kind==='directory'?'文件夹':'文件'],['大小',formatBytes(x.size)],['创建时间',new Date(x.createdAt).toLocaleString()],['修改时间',new Date(x.modifiedAt).toLocaleString()]];if(x.kind==='directory'){rows.push(['包含内容',x.fileCount+' 个文件，'+x.folderCount+' 个文件夹'])}for(const [key,value] of rows){const dt=document.createElement('dt'),dd=document.createElement('dd');dt.textContent=key;dd.textContent=value;list.append(dt,dd)}document.getElementById('infoPartial').textContent=x.isPartial?'部分内容无法读取，以上为可读取部分。':'';infoDialog.hidden=false}catch(e){stopBusy();showToast(e.message,true)}}
        document.getElementById('infoClose').onclick=()=>infoDialog.hidden=true;
        async function remove(entries){entries=entries.filter(el=>el.dataset.protected!=='true');if(!entries.length||!confirm('确定删除所选项目？此操作无法撤销。'))return;setBusy('正在删除','请稍候…');try{for(const el of entries){const a=el.querySelector('.itemLink'),url=a.href;const r=await fetch(url,{method:'DELETE'});if(!r.ok)throw new Error('删除失败：'+el.querySelector('.name').textContent)}location.reload()}catch(e){stopBusy();showToast(e.message,true)}}
        document.querySelectorAll('.item').forEach(el=>{const pick=el.querySelector('.pick');if(pick)pick.onchange=()=>{el.classList.toggle('selected',pick.checked);updateSelection()};const menu=el.querySelector('.itemMenu');el.querySelector('.more')?.addEventListener('click',e=>{e.stopPropagation();document.querySelectorAll('.itemMenu').forEach(m=>{if(m!==menu)m.hidden=true});menu.hidden=!menu.hidden});el.querySelector('.openFolder')?.addEventListener('click',()=>location.href=el.querySelector('.itemLink').href);el.querySelector('.renameOne')?.addEventListener('click',()=>openRename(el));el.querySelector('.compressOne')?.addEventListener('click',()=>startOperation('compress',{paths:[el.dataset.path]},'正在压缩'));el.querySelector('.extractOne')?.addEventListener('click',()=>startOperation('extract',{path:el.dataset.path},'正在解压'));el.querySelector('.infoOne')?.addEventListener('click',()=>showInfo(el));el.querySelector('.deleteOne')?.addEventListener('click',()=>remove([el]))});
        document.onclick=()=>document.querySelectorAll('.itemMenu').forEach(m=>m.hidden=true);document.querySelector('.itemMenu')?.addEventListener('click',e=>e.stopPropagation());
        function selected(){return [...document.querySelectorAll('.pick:checked')].map(x=>x.closest('.item'))}function updateSelection(){const n=selected().length;document.getElementById('deleteSelected').hidden=n===0;document.getElementById('compressSelected').hidden=n===0;document.getElementById('selectAll').checked=n>0&&n===document.querySelectorAll('.pick').length}
        document.getElementById('selectAll').onchange=e=>{document.querySelectorAll('.pick').forEach(p=>{p.checked=e.target.checked;p.closest('.item').classList.toggle('selected',p.checked)});updateSelection()};document.getElementById('deleteSelected').onclick=()=>remove(selected());document.getElementById('compressSelected').onclick=()=>startOperation('compress',{paths:selected().map(el=>el.dataset.path)},'正在压缩');
        document.getElementById('gridView').onclick=()=>setView('grid');document.getElementById('listView').onclick=()=>setView('list');function setView(v){files.className='files '+v;document.getElementById('gridView').classList.toggle('active',v==='grid');document.getElementById('listView').classList.toggle('active',v==='list');localStorage.setItem('fte-view',v)}setView(localStorage.getItem('fte-view')||'grid');
        document.querySelectorAll('[data-sort]').forEach(b=>b.onclick=()=>{const key=b.dataset.sort,items=[...document.querySelectorAll('.item')];if(!items.length)return;const desc=b.dataset.dir!=='desc';document.querySelectorAll('[data-sort]').forEach(x=>x.dataset.dir='');b.dataset.dir=desc?'desc':'asc';items.sort((a,c)=>{let x=a.dataset[key],y=c.dataset[key];if(key!=='name'){x=+x;y=+y}return (x>y?1:x<y?-1:0)*(desc?-1:1)}).forEach(x=>files.appendChild(x))});
        let dragDepth=0;window.addEventListener('dragenter',e=>{if([...e.dataTransfer.types].includes('Files')){dragDepth++;document.body.classList.add('dragging')}});window.addEventListener('dragleave',()=>{if(--dragDepth<=0)document.body.classList.remove('dragging')});window.addEventListener('dragover',e=>e.preventDefault());window.addEventListener('drop',e=>{e.preventDefault();dragDepth=0;document.body.classList.remove('dragging');upload([...e.dataTransfer.files])});
        document.body.dataset.current='__CURRENT_HREF__';
        </script></body></html>
        """;
}
