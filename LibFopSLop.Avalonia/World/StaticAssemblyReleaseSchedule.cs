namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Decides when retired static-cell assembly arrays may be handed back to
    /// <see cref="StaticCellBufferPool"/> for reuse. Arrays retired under build sequence S were last
    /// referenced by meshes built before S, so releasing S asserts that no mesh older than S is still
    /// read anywhere (GPU uploads, picking, selection extraction, diagnostics).
    /// <para>
    /// The rule is deliberately two generations deep: when build A becomes the active static mesh and
    /// every queued cell upload has drained (which covers parts of A and of any older build), the
    /// previously active build P is released. Arrays released that way were referenced only by meshes
    /// older than P, which stopped being active when P itself was activated, so a reader that captured
    /// the previous mesh just before A's activation can never see a rented array. Builds that never
    /// become active (a prepared build superseded before upload) are skipped; their retirements carry a
    /// newer sequence and are released by a later activation.
    /// </para>
    /// All members are called from the render thread.
    /// </summary>
    internal sealed class StaticAssemblyReleaseSchedule
    {
        private long _activeSequence = -1;
        private long _previousSequence = -1;
        private long _releasedSequence = -1;
        private bool _activeUploaded;
        private long _releases;

        /// <summary>Build sequence of the active static mesh, or -1.</summary>
        public long ActiveSequence => _activeSequence;

        /// <summary>Build sequence of the static mesh active before the current one, or -1.</summary>
        public long PreviousSequence => _previousSequence;

        /// <summary>Newest sequence handed to the pool, or -1.</summary>
        public long ReleasedSequence => _releasedSequence;

        /// <summary>Whether every cell upload queued up to the active build has completed.</summary>
        public bool ActiveUploaded => _activeUploaded;

        /// <summary>Number of release decisions made since the last reset.</summary>
        public long Releases => _releases;

        /// <summary>
        /// Records that the mesh produced by build <paramref name="sequence"/> is now the active static
        /// mesh. Its cell uploads may still be pending. A sequence that is unknown (negative) or not newer
        /// than the active one breaks the ordering this schedule relies on, so the history is dropped and
        /// nothing is released until a newer build has been activated on top of it and fully uploaded.
        /// </summary>
        public void Activate(long sequence)
        {
            if (sequence < 0 || sequence <= _activeSequence)
            {
                Reset();
                if (sequence >= 0)
                {
                    _activeSequence = sequence;
                }

                return;
            }

            _previousSequence = _activeSequence;
            _activeSequence = sequence;
            _activeUploaded = false;
        }

        /// <summary>
        /// Called on a frame where no static upload (cell queue or standby whole mesh) is outstanding.
        /// Returns the build sequence that may now be passed to
        /// <see cref="WorldStaticCellCache.ReleaseRetiredAssemblyBuffers"/>, or -1 when nothing new may be
        /// released.
        /// </summary>
        public long UploadsDrained()
        {
            if (_activeSequence < 0)
            {
                return -1;
            }

            _activeUploaded = true;
            if (_previousSequence < 0 || _previousSequence <= _releasedSequence)
            {
                return -1;
            }

            _releasedSequence = _previousSequence;
            _releases++;
            return _previousSequence;
        }

        /// <summary>Forgets every activation (GL context loss, scene reset, out-of-order activation).</summary>
        public void Reset()
        {
            _activeSequence = -1;
            _previousSequence = -1;
            _activeUploaded = false;
        }
    }
}
