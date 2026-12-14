using System;
using System.Runtime.InteropServices;

namespace FileSwapper;
sealed class WorkspaceWatch : IDisposable
{
    readonly EventProc callback;
    readonly IntPtr hook;
    public WorkspaceWatch(Action changed)
    {
        callback=(_,_,_,_,_,_,_)=>{try{OverlayPolicy.Invalidate();changed();}catch(Exception ex){App.Log(ex.Message);}};
        hook=SetWinEventHook(3,3,IntPtr.Zero,callback,0,0,0);
    }
    public void Dispose(){if(hook!=IntPtr.Zero)UnhookWinEvent(hook);GC.KeepAlive(callback);}
    delegate void EventProc(IntPtr hook,uint eventId,IntPtr hwnd,int objectId,int child,uint thread,uint time);
    [DllImport("user32.dll")]static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,EventProc callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")]static extern bool UnhookWinEvent(IntPtr hook);
}
