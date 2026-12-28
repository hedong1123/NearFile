using System.Windows;
using System.Windows.Threading;

namespace NearFile;

// Expose CF_HDROP as soon as the mouse starts moving. Only publish the paths
// when Explorer asks for them and all of the files are fully written.
sealed class DeferredFiles(Task<string[]> download) : IDataObject
{
    public object? GetData(string format, bool autoConvert)
    {
        if (!GetDataPresent(format)) return null;
        if (!download.IsCompleted)
        {
            var frame = new DispatcherFrame();
            _ = download.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        return download.IsCompletedSuccessfully ? download.Result : null;
    }
    public object? GetData(string format) => GetData(format, false);
    public object? GetData(Type format) => GetData(format.FullName!);
    public bool GetDataPresent(string format) => format == DataFormats.FileDrop;
    public bool GetDataPresent(string format, bool autoConvert) => GetDataPresent(format);
    public bool GetDataPresent(Type format) => GetDataPresent(format.FullName!);
    public string[] GetFormats() => [DataFormats.FileDrop];
    public string[] GetFormats(bool autoConvert) => GetFormats();
    public void SetData(object data) => throw new NotSupportedException();
    public void SetData(string format, object data) => throw new NotSupportedException();
    public void SetData(string format, object data, bool autoConvert) => throw new NotSupportedException();
    public void SetData(Type format, object data) => throw new NotSupportedException();
}
