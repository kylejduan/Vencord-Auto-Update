using System;
using System.Threading;
namespace VencordAutoUpdate {
internal sealed class UserEnrollment:IDisposable {
    readonly object gate=new object();readonly BrokerSchedule schedule;
    readonly RootNotifications notifications;readonly IWorkerLauncher launcher;readonly Action<string> report;readonly Action retiredDrained;
    readonly Func<Func<bool>,bool> userFilesystem;
    readonly ScheduledDispatch deadline;readonly Timer dispatch,watchdog,completionProbe,resubscribe;int resubscribeAttempts;readonly ManualResetEvent drained=new ManualResetEvent(true);
    IWorkerProcess worker,stopWorker;DeferredProcessWaits processes;
    bool stopping,disposed,workerUnobserved,stopUnobserved;int fileChangeQueued;
    internal readonly UserSession User;
    internal DateTime? LastLaunch {get{lock(gate)return schedule.LastLaunch;}}
    internal UserEnrollment(UserSession user,IWorkerLauncher launcher,Action<string> report,DateTime? previousLaunch,Action retiredDrained,Func<Func<bool>,bool> userFilesystem=null) {
        User=user;this.launcher=launcher;this.report=report;this.retiredDrained=retiredDrained;schedule=new BrokerSchedule(previousLaunch);
        this.userFilesystem=userFilesystem ?? (action=>action());
        notifications=new RootNotifications(user.Profile,user.Roots,FilesChanged);
        dispatch=new Timer(Dispatch,null,Timeout.Infinite,Timeout.Infinite);deadline=new ScheduledDispatch(schedule,delegate{return BrokerClock.Now;},delegate(int delay){dispatch.Change(delay,Timeout.Infinite);});watchdog=new Timer(Watchdog,null,Timeout.Infinite,Timeout.Infinite);completionProbe=new Timer(ProbeCompletion,null,Timeout.Infinite,Timeout.Infinite);resubscribe=new Timer(Resubscribe,null,Timeout.Infinite,Timeout.Infinite);
    }
    internal void Signal(){QueueSignal(false);}
    void FilesChanged(){
        // Only coalesce native callbacks. A session signal may need an earlier dispatch.
        if(Interlocked.Exchange(ref fileChangeQueued,1)==0)QueueSignal(true);
    }
    void QueueSignal(bool fileChange) {
        ThreadPool.QueueUserWorkItem(delegate {
            lock(gate) {
                if(fileChange)Interlocked.Exchange(ref fileChangeQueued,0);
                if(stopping)return;
                DropProcesses();
                DateTime? previous=schedule.Due;
                schedule.Signal(BrokerClock.Now,fileChange);
                if(schedule.Due!=previous)Arm();
            }
        });
    }
    void Arm(){deadline.Arm();}
    void DropProcesses(){if(processes!=null){processes.Dispose();processes=null;}}
    void Dispatch(object unused) {
        lock(gate) {
            if(stopping || !deadline.Take())return;
            try {
                // Subscribe before starting a worker's snapshot. Failure retains bounded pending work.
                Subscribed(userFilesystem(notifications.Refresh));worker=launcher.Launch(User,false);drained.Reset();
                IWorkerProcess launched=worker;worker.OnExit(delegate(int result){Completed(launched,result);});watchdog.Change(225000,Timeout.Infinite);
            }catch(Exception e) {
                report("Worker dispatch failed for "+User.Sid+": "+e.Message);
                // A successful process creation is ownership, even if callback registration
                // fails. Retain the handle and block replacement until drain is observed.
                if(worker!=null){workerUnobserved=true;ArmCompletionProbe();watchdog.Change(225000,Timeout.Infinite);return;}
                schedule.Complete(22,0,BrokerClock.Now);Arm();
            }
        }
    }
    // A directory that could not be subscribed is retried at 1, 2 and 4 minutes. Success after a
    // gap queues one reconciliation, because changes inside that directory were not observed.
    void Subscribed(bool complete) {
        if(complete){resubscribeAttempts=0;resubscribe.Change(Timeout.Infinite,Timeout.Infinite);return;}
        if(resubscribeAttempts<3){resubscribe.Change(60000<<resubscribeAttempts,Timeout.Infinite);resubscribeAttempts++;}
    }
    void Resubscribe(object unused) {
        lock(gate) {
            if(stopping || disposed)return;
            bool complete;
            try{complete=userFilesystem(notifications.Refresh);}catch(Exception e){report("Directory subscription retry failed for "+User.Sid+": "+e.Message);complete=false;}
            if(complete){resubscribeAttempts=0;DropProcesses();schedule.Signal(BrokerClock.Now);Arm();}
            else Subscribed(false);
        }
    }
    void Completed(IWorkerProcess process,int result) {
        lock(gate) {
            if(!Object.ReferenceEquals(worker,process))return;workerUnobserved=false;
            watchdog.Change(Timeout.Infinite,Timeout.Infinite);
            if(worker!=null){worker.Dispose();worker=null;}ArmCompletionProbe();
            if(stopWorker==null)MarkDrained();if(stopping)return;
            result=WorkerProtocol.Normalize(result);int mask=WorkerProtocol.DeferredMask(result),live=0;
            DropProcesses();
            if(mask!=0) {
                try {
                    userFilesystem(delegate{processes=DeferredProcessWaits.Capture(User.Roots,mask,Exited);return true;});
                    if(!processes.Known){DropProcesses();result=22;}
                    else live=processes.LiveMask;
                }catch(Exception e){report("Process exit enrollment failed: "+e.Message);DropProcesses();result=22;}
            }
            schedule.Complete(result,live,BrokerClock.Now);if(schedule.Due.HasValue)DropProcesses();Arm();
        }
    }
    void Exited() {
        lock(gate){if(stopping || processes==null || !processes.AnyExited)return;DropProcesses();schedule.ProcessesExited(BrokerClock.Now);Arm();}
    }
    void MarkDrained(){drained.Set();if(stopping)retiredDrained();}
    void RequestStop() {
        if(worker==null || stopWorker!=null)return;
        try {
            stopWorker=launcher.Launch(User,true);drained.Reset();
            IWorkerProcess launched=stopWorker;stopWorker.OnExit(delegate(int result){StopCompleted(launched,result);});
        }catch(Exception e){if(stopWorker!=null){stopUnobserved=true;ArmCompletionProbe();}report("Unable to request ordinary-user stop for "+User.Sid+": "+e.Message);}
    }
    void StopCompleted(IWorkerProcess process,int result) {
        lock(gate){if(!Object.ReferenceEquals(stopWorker,process))return;stopUnobserved=false;if(result!=0)report("Orderly stop invocation failed for "+User.Sid+", exit "+result);stopWorker.Dispose();stopWorker=null;ArmCompletionProbe();ObserveWorkerExit();if(worker==null)MarkDrained();}
    }
    void ArmCompletionProbe() {
        // Registration failure must not lose a later exit after session retirement.
        // One bounded handle check per second exists only while owned work lacks a wait.
        bool pending=(workerUnobserved && worker!=null) || (stopUnobserved && stopWorker!=null);
        completionProbe.Change(pending?1000:Timeout.Infinite,Timeout.Infinite);
    }
    void ProbeCompletion(object unused){lock(gate){if(disposed)return;ObserveUnregisteredExits();ArmCompletionProbe();}}
    void ObserveWorkerExit(){int result;if(workerUnobserved && worker!=null && worker.TryGetExitCode(out result))Completed(worker,result);}
    void ObserveUnregisteredExits(){ObserveWorkerExit();int result;if(stopUnobserved && stopWorker!=null && stopWorker.TryGetExitCode(out result))StopCompleted(stopWorker,result);}
    void Watchdog(object unused){lock(gate){ObserveUnregisteredExits();if(worker==null)return;report("Worker exceeded 225 seconds for "+User.Sid+"; requesting orderly stop, never terminating its repair transaction.");RequestStop();}}
    internal void StopDispatch(){lock(gate){if(stopping)return;stopping=true;schedule.Stop();dispatch.Change(Timeout.Infinite,Timeout.Infinite);resubscribe.Change(Timeout.Infinite,Timeout.Infinite);watchdog.Change(Timeout.Infinite,Timeout.Infinite);notifications.Dispose();DropProcesses();RequestStop();}}
    internal bool WaitForDrain(int milliseconds) {
        // Explicit shutdown waits can also observe owned handles promptly within
        // the caller budget; they are not required for retirement wakeups.
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        do {
            lock(gate){ObserveUnregisteredExits();if(drained.WaitOne(0))return true;}
            int remaining=milliseconds-(int)elapsed.ElapsedMilliseconds;if(remaining<=0)return false;
            drained.WaitOne(Math.Min(remaining,100));
        }while(true);
    }
    public void Dispose() {
        StopDispatch();lock(gate){if(disposed)return;if(!drained.WaitOne(0))throw new InvalidOperationException("Owned worker remains active; binary replacement must be refused.");disposed=true;dispatch.Dispose();resubscribe.Dispose();watchdog.Dispose();completionProbe.Dispose();drained.Dispose();}
    }
}
}
