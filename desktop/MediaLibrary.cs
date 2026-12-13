using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

// Only paths registered by a desktop picker, a selected share or the phone inbox
// are addressable. No file server or whole-folder mapping is exposed on the LAN.
internal sealed class MediaLibrary : IDisposable
{
    const string MediaHost = "https://media.airview.local/";
    const int Limit = 5000;
    static readonly Dictionary<string,string> Types = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
        {".mp4","video/mp4"},{".m4v","video/mp4"},{".mov","video/mp4"},{".webm","video/webm"},
        {".mkv","video/x-matroska"},{".avi","video/x-msvideo"},{".wmv","video/x-ms-wmv"},{".ogv","video/ogg"},
        {".mp3","audio/mpeg"},{".m4a","audio/mp4"},{".wav","audio/wav"},{".aac","audio/aac"},
        {".ogg","audio/ogg"},{".opus","audio/ogg"},{".flac","audio/flac"},{".weba","audio/webm"}
    };
    sealed class Request {
        public string action {get;set;} public string path {get;set;} public string id {get;set;}
        public string url {get;set;} public bool play {get;set;} public bool temporary {get;set;}
    }
    sealed class Entry {
        public string id {get;set;} public string path {get;set;} public string folder {get;set;}
        public string origin {get;set;} public long size {get;set;} public bool temporary {get;set;}
    }
    sealed class Catalog {
        public List<Entry> entries = new List<Entry>();
        public List<string> folders = new List<string>();
    }
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 24 * 1024 * 1024 };
    readonly Form owner;
    readonly Action<string> publish;
    readonly string store;
    Catalog catalog = new Catalog();
    volatile bool disposed;
    bool scanning;
    int subtitleRequest;
    CoreWebView2 browser;

    public MediaLibrary(Form owner, Action<string> publish, string directory) {
        this.owner = owner; this.publish = publish;
        store = Path.Combine(directory, "catalog.json");
        try {
            if (File.Exists(store)) catalog = json.Deserialize<Catalog>(File.ReadAllText(store)) ?? new Catalog();
            catalog.entries.RemoveAll(f => f == null || String.IsNullOrEmpty(f.path) || !Types.ContainsKey(Path.GetExtension(f.path)));
        } catch { catalog = new Catalog(); }
    }
    void Event(object value) { if (!disposed) publish(json.Serialize(new { type="library", value })); }
    void Notice(string message) { Event(new {action="notice", message}); }
    void Refresh(string play = "", string message = "", bool save = true, string[] queue = null) {
        if (save) {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(store));
                string tmp = store + "." + Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp, json.Serialize(new {entries=catalog.entries.Where(x=>!x.temporary).ToList(),catalog.folders}));
                if (File.Exists(store)) File.Replace(tmp, store, null); else File.Move(tmp, store);
            } catch { message="无法保存影音库，请检查用户目录的写入权限。"; }
        }
        Event(new {action="sync", play, queue, message, catalog.folders, scanning, items=catalog.entries.Select(e=>new {
            e.id,e.path,e.origin,e.folder,e.size,e.temporary,title=Path.GetFileNameWithoutExtension(e.path),
            kind=Types[Path.GetExtension(e.path)].StartsWith("audio")?"audio":"video", url=MediaHost+e.id+Path.GetExtension(e.path)
        }).ToArray()});
    }
    static Entry Inspect(string path, string folder, string origin, bool temporary) {
        try {
            var file = new FileInfo(path);
            if (!Types.ContainsKey(file.Extension) || !file.Exists || (file.Attributes & FileAttributes.ReparsePoint)!=0) return null;
            return new Entry {id=Guid.NewGuid().ToString("N"),path=file.FullName,origin=origin,folder=folder,size=file.Length,temporary=temporary};
        } catch { return null; }
    }
    void Add(List<Entry> files, bool play, string folder, bool incomplete) {
        var known = catalog.entries.ToDictionary(x=>x.path,StringComparer.OrdinalIgnoreCase);
        var added = new List<Entry>();
        var selected=new List<string>();
        foreach (var entry in files) {
            Entry prev;
            if (!known.TryGetValue(entry.path,out prev)) {
                if (known.Count >= Limit) {incomplete=true; break;}
                known.Add(entry.path,entry); added.Add(entry); prev=entry;
            } else { prev.size=entry.size; if (!entry.temporary) prev.temporary=false; }
            if (play) selected.Add(prev.id);
        }
        if (folder!=null && !catalog.folders.Contains(folder,StringComparer.OrdinalIgnoreCase)) catalog.folders.Add(folder);
        catalog.entries.InsertRange(0,added);
        string note = incomplete ? "部分目录不可用或已到 5000 条上限，已添加 "+added.Count+" 项。" :
            files.Count==0?"未找到可用的影音文件。":added.Count==0?"影音库已是最新。":"已添加 "+added.Count+" 项";
        Refresh(selected.FirstOrDefault()??"", note, true, selected.Distinct().ToArray());
    }
    async void Scan(string folder) {
        if (scanning) { Notice("正在扫描，请稍候。"); return; }
        scanning=true; Event(new {action="busy",scanning});
        try {
            var files = new List<Entry>(); bool incomplete = false;
            await Task.Run(()=> {
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
                var queue = new Queue<string>(); queue.Enqueue(folder);
                int visited=0;
                while (!disposed && queue.Count>0 && files.Count<Limit && ++visited<=10000) {
                    string dir=queue.Dequeue();
                    try {
                        foreach (var path in Directory.EnumerateFileSystemEntries(dir)) {
                            if (disposed || files.Count>=Limit) {incomplete=true;break;}
                            var attrs=File.GetAttributes(path);
                            if ((attrs & (FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))!=0) continue;
                            if ((attrs & FileAttributes.Directory)!=0) {queue.Enqueue(path);continue;}
                            var entry=Inspect(path,folder,folder.StartsWith(@"\\")?"家庭 NAS":"本地目录",false);
                            if (entry!=null) files.Add(entry);
                        }
                    } catch (IOException) {incomplete=true;} catch (UnauthorizedAccessException) {incomplete=true;}
                }
                incomplete |= queue.Count>0;
            });
            if (disposed) return;
            scanning=false;
            Add(files,false,folder,incomplete);
        } catch { scanning=false; Refresh("","目录不可用，请先在资源管理器中确认访问权限。",false); }
    }
    public async void Handle(string payload) {
        try {
            var request=json.Deserialize<Request>(payload);
            var entry=catalog.entries.FirstOrDefault(x=>x.id==request.id);
            switch(request.action) {
                case "sync": Refresh("","",false); break;
                case "pick":
                    using (var pick=new OpenFileDialog {Multiselect=true,RestoreDirectory=true,Title="打开影音文件",Filter="视频与音频|"+String.Join(";",Types.Keys.Select(x=>"*"+x))}) {
                        if (pick.ShowDialog(owner)!=DialogResult.OK) return;
                        string[] paths=pick.FileNames;
                        var files=await Task.Run(()=>paths.Select(path=>Inspect(path,null,path.StartsWith(@"\\")?"家庭 NAS":"本地文件",request.temporary)).Where(x=>x!=null).ToList());
                        if (!disposed) Add(files,request.play,null,false);
                    }
                    break;
                case "inbox":
                    string inbox=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"AirView");
                    string pathIn=Path.GetFullPath(request.path);
                    if (!String.Equals(Path.GetDirectoryName(pathIn),inbox,StringComparison.OrdinalIgnoreCase)) return;
                    var incoming=Inspect(pathIn,null,"手机传片",false);
                    if (incoming!=null) Add(new List<Entry>{incoming},request.play,null,false);
                    break;
                case "folder":
                    using (var pick=new FolderBrowserDialog {Description="选择影音目录或已连接的网络驱动器",ShowNewFolderButton=false})
                        if (pick.ShowDialog(owner)==DialogResult.OK) Scan(pick.SelectedPath);
                    break;
                case "share":
                    if (!Regex.IsMatch(request.path??"",@"^\\\\[\p{L}\p{N}_][\p{L}\p{N}_.-]*\\[^\\/:*?""<>|]+(?:\\[^/:*?""<>|]*)?$")) {Notice(@"请输入共享路径，如 \\NAS\Movies");return;}
                    Scan(Path.GetFullPath(request.path).TrimEnd('\\'));break;
                case "refresh": if (catalog.folders.Contains(request.path)) Scan(request.path);break;
                case "unlink":
                    if (catalog.folders.Remove(request.path)) {catalog.entries.RemoveAll(x=>x.folder==request.path);Refresh("","已移除来源，原文件仍保留。");}break;
                case "remove": if (entry!=null) {catalog.entries.Remove(entry);Refresh("","已移出影音库，原文件仍保留。");}break;
                case "external":
                    if (entry!=null && File.Exists(entry.path)) Process.Start(new ProcessStartInfo(entry.path){UseShellExecute=true});
                    else Notice("找不到原文件，请检查目录是否在线。");break;
                case "web":
                    Uri uri;
                    if (!Uri.TryCreate(request.url,UriKind.Absolute,out uri) || (uri.Scheme!="https" && uri.Scheme!="http") || uri.UserInfo.Length!=0) return;
                    if (MessageBox.Show(owner,"在默认浏览器中打开以下网站？\n\n"+uri.IdnHost+"\n"+uri.GetLeftPart(UriPartial.Path).Substring(0,Math.Min(220,uri.GetLeftPart(UriPartial.Path).Length)),AirView.ProductTitle,MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.OK)
                        Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});
                    break;
                case "subtitle": case "match":
                    int generation=++subtitleRequest;
                    string file=null;
                    if (request.action=="subtitle") {
                        using (var pick=new OpenFileDialog {Filter="字幕文件|*.srt;*.vtt",Title="选择外挂字幕",RestoreDirectory=true}) {
                            if (pick.ShowDialog(owner)!=DialogResult.OK) return;
                            file=pick.FileName;
                        }
                    } else if (entry==null) return;
                    string text=await Task.Run(()=>ReadSubtitle(file,entry));
                    if(generation!=subtitleRequest) return;
                    if (text!=null) Event(new {action="subtitle",request.id,text});
                    else if (file!=null) Notice("请使用不超过 2 MB 的 SRT 或 VTT 字幕。");
                    break;
            }
        } catch { Notice("打开失败，请检查文件、共享目录或系统默认应用。"); }
    }
    static string ReadSubtitle(string file, Entry entry) {
        if (file==null) file=new[]{".srt",".vtt",".zh.srt",".zh.vtt"}.Select(ext=>Path.ChangeExtension(entry.path,ext)).FirstOrDefault(File.Exists);
        if (file==null || !Regex.IsMatch(file,@"\.(srt|vtt)$",RegexOptions.IgnoreCase) || new FileInfo(file).Length>2097152) return null;
        try { return File.ReadAllText(file,new UTF8Encoding(false,true)); }
        catch(DecoderFallbackException) { return File.ReadAllText(file,Encoding.GetEncoding(54936)); }
    }

    public void Attach(CoreWebView2 web) {
        browser=web;
        web.AddWebResourceRequestedFilter(MediaHost+"*",CoreWebView2WebResourceContext.All);
        web.WebResourceRequested+=Serve;
    }
    async void Serve(object sender,CoreWebView2WebResourceRequestedEventArgs args) {
        var request=args.Request;
        if (!request.Uri.StartsWith(MediaHost,StringComparison.Ordinal)) return;
        var wait=args.GetDeferral();
        FileStream stream=null;
        try {
            string key=request.Uri.Substring(MediaHost.Length);
            Entry file=catalog.entries.FirstOrDefault(x=>String.Equals(x.id+Path.GetExtension(x.path),key,StringComparison.OrdinalIgnoreCase));
            if (file==null || (request.Method!="GET" && request.Method!="HEAD")) throw new FileNotFoundException();
            string range=request.Headers.Contains("Range")?request.Headers.GetHeader("Range"):"";
            stream=await Task.Run(()=>new FileStream(file.path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.RandomAccess));
            if (disposed) return;
            long length=stream.Length,start=0,end=length-1;
            bool partial=range.Length!=0;
            string headers="Content-Type: "+Types[Path.GetExtension(file.path)]+"\r\nAccept-Ranges: bytes\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: https://airview.local\r\n";
            if (partial) {
                var match=Regex.Match(range,@"^bytes=(\d*)-(\d*)$");
                if (match.Groups[1].Length>0) start=long.Parse(match.Groups[1].Value);
                if (match.Groups[2].Length>0) {
                    long last=long.Parse(match.Groups[2].Value);
                    if (match.Groups[1].Length==0) start=Math.Max(0,length-last); else end=Math.Min(end,last);
                }
                if (!match.Success || (match.Groups[1].Length==0 && match.Groups[2].Length==0) || start>end) {
                    args.Response=browser.Environment.CreateWebResourceResponse(null,416,"Range Not Satisfiable","Content-Range: bytes */"+length);return;
                }
                headers+="Content-Range: bytes "+start+"-"+end+"/"+length+"\r\n";
            }
            long count=end-start+1;
            headers+="Content-Length: "+count+"\r\n";
            Stream body=request.Method=="HEAD"?null:new Segment(stream,start,count);
            args.Response=browser.Environment.CreateWebResourceResponse(body,partial?206:200,partial?"Partial Content":"OK",headers);
            if (body!=null) stream=null; // WebView owns the response stream until it finishes reading.
        } catch {
            if (!disposed) args.Response=browser.Environment.CreateWebResourceResponse(null,404,"Not Found","");
        } finally {
            if (stream!=null) stream.Dispose();
            if (!disposed) wait.Complete();
        }
    }
    sealed class Segment : Stream {
        readonly Stream file;
        readonly long start,count;
        public Segment(Stream file,long offset,long count) {this.file=file;start=offset;this.count=count;file.Position=offset;}
        public override bool CanRead {get{return true;}}
        public override bool CanSeek {get{return true;}}
        public override bool CanWrite {get{return false;}}
        public override long Length {get{return count;}}
        public override long Position {get{return file.Position-start;}set{file.Position=start+value;}}
        public override int Read(byte[] buffer,int index,int amount) {return file.Read(buffer,index,(int)Math.Max(0,Math.Min(amount,count-Position)));}
        public override long Seek(long offset,SeekOrigin origin) {Position=(origin==SeekOrigin.Current?Position:origin==SeekOrigin.End?count:0)+offset;return Position;}
        public override void Flush() {}
        public override void Write(byte[] buffer,int offset,int size) {throw new NotSupportedException();}
        public override void SetLength(long size) {throw new NotSupportedException();}
        protected override void Dispose(bool disposing) {if(disposing)file.Dispose();base.Dispose(disposing);}
    }
    public void Dispose(){disposed=true;if(browser!=null)browser.WebResourceRequested-=Serve;}
}
