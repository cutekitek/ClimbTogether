using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public static class Chunker
    {
        public const int DefaultChunkSize = 16 * 1024;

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
        public int Received => _received;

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
                    if (transferId == reference) return Result.Duplicate;
                    if ((int)(transferId - reference) < 0) return Result.Stale;
                }
                _active = true; _transfer = transferId;
                _parts = new byte[count][]; _received = 0; _bytes = 0;
            }

            if (count != _parts.Length) return Result.Rejected;
            if (_parts[index] != null) return Result.Duplicate;
            if (_bytes + data.Length > MaxTotalBytes)
            {
                _active = false; _parts = null; _received = 0; _bytes = 0;
                _hasLast = true; _lastTransfer = _transfer;
                return Result.Rejected;
            }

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
