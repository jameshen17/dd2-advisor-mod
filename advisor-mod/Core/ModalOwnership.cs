using System;

namespace DD2Advisor
{
    // The settings view owns the lease only while it can accept raw input.
    internal sealed class ModalOwnership
    {
        private IDisposable current;
        internal bool IsOpen { get { return current != null; } }

        internal IDisposable Acquire()
        {
            if (IsOpen) throw new InvalidOperationException("Settings input is already captured");
            return current = new Lease(this);
        }

        private sealed class Lease : IDisposable
        {
            private readonly ModalOwnership owner;
            internal Lease(ModalOwnership owner) { this.owner = owner; }

            public void Dispose()
            {
                if (ReferenceEquals(owner.current, this)) owner.current = null;
            }
        }
    }
}
