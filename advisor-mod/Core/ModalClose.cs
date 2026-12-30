namespace DD2Advisor
{
    internal enum ModalUpdate { Block, Process, Release }

    internal sealed class ModalClose
    {
        private int requested = -1, drained = -1;
        private float deadline;
        internal bool Closing { get { return requested >= 0; } }

        internal void Request(int frame, float now)
        {
            if (Closing) return;
            requested = frame;
            deadline = now + 2f;
        }

        internal bool Expired(float now) { return Closing && now >= deadline; }

        internal ModalUpdate Update(int frame, float now, bool hasModule, bool supported,
            bool sameDrainedModule, bool controlsHeld)
        {
            if (Expired(now)) return ModalUpdate.Release;
            if (!Closing) return ModalUpdate.Block;
            if (hasModule && !supported) return ModalUpdate.Release;
            if (hasModule && sameDrainedModule && CanRelease(frame, controlsHeld)) return ModalUpdate.Release;
            return CanProcess(frame) ? ModalUpdate.Process : ModalUpdate.Block;
        }

        internal bool CanProcess(int frame) { return Closing && frame > requested; }

        internal void Processed(int frame, bool controlsHeld)
        {
            if (CanProcess(frame)) drained = controlsHeld ? -1 : frame;
        }

        internal bool CanRelease(int frame, bool controlsHeld)
        {
            return drained >= 0 && frame > drained && !controlsHeld;
        }
    }
}
