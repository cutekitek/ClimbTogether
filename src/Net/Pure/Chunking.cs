using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>Splits a large blob into transfer chunks.</summary>
    public static class Chunker
    {
        public const int DefaultChunkSize = 16 * 1024;

        /// <summary>Always returns at least one chunk (an empty blob gives one empty chunk).</summary>
        public static List<byte[]> Split(byte[] data, int chunkSize = DefaultChunkSize)
        {
            if (chunkSize <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSize));
            data = data ?? Array.Empty<byte>();
            var list = new List<byte[]>(Math.Max(1, (data.Length + chunkSize - 1) / chunkSize));
            if (data.Length == 0) { list.Add(Array.Empty<byte>()); return list; }
            for (int off = 0; off < data.Length; off += chunkSize)
            {
                int n = Math.Min(chunkSize, data.Length - off);
                var c = new byte[n];
                Buffer.BlockCopy(data, off, c, 0, n);
                list.Add(c);
            }
            return list;
        }
    }

    /// <summary>
    /// Reassembles one chunked transfer at a time. Tolerates out-of-order and duplicate chunks; a newer transfer id
    /// supersedes an incomplete older one; chunks of older transfers are ignored. Validates every field (input
    /// comes from the network).
    /// </summary>
    public sealed class ChunkAssembler
    {
        public enum Result { Accepted, Complete, Duplicate, Stale, Rejected }

        public int MaxChunks = 4096;
        public int MaxChunkSize = Chunker.DefaultChunkSize;
        public int MaxTotalBytes = 32 * 1024 * 1024;

        private bool _active, _hasLast;
        private uint _transfer, _lastTransfer;
        private byte[][] _parts;
        private int _received, _bytes;

        public bool IsActive => _active;
        public uint TransferId => _transfer;
        public int Received => _received;
        public int Expected => _parts?.Length ?? 0;

        /// <summary>Forgets everything, including which transfer completed last (new session: ids may restart).</summary>
        public void Reset() { _active = false; _parts = null; _received = 0; _bytes = 0; _hasLast = false; }

        public Result Add(uint transferId, int index, int count, byte[] data, out byte[] complete)
        {
            complete = null;
            data = data ?? Array.Empty<byte>();
            if (count <= 0 || count > MaxChunks || index < 0 || index >= count || data.Length > MaxChunkSize) return Result.Rejected;

            if (!_active || transferId != _transfer)
            {
                uint reference = _active ? _transfer : _lastTransfer;
                if (_active || _hasLast)
                {
                    if (transferId == reference) return Result.Duplicate; // late chunk of the transfer we just completed
                    if ((int)(transferId - reference) < 0) return Result.Stale;
                }
                _active = true; _transfer = transferId;
                _parts = new byte[count][]; _received = 0; _bytes = 0;
            }

            if (count != _parts.Length) return Result.Rejected;
            if (_parts[index] != null) return Result.Duplicate;
            if (_bytes + data.Length > MaxTotalBytes) { Reset(); return Result.Rejected; }

            _parts[index] = data; _received++; _bytes += data.Length;
            if (_received < _parts.Length) return Result.Accepted;

            complete = new byte[_bytes];
            int off = 0;
            foreach (var p in _parts) { Buffer.BlockCopy(p, 0, complete, off, p.Length); off += p.Length; }
            _active = false; _parts = null; _hasLast = true; _lastTransfer = _transfer;
            return Result.Complete;
        }
    }
}
