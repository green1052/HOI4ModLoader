namespace Performance;

/// <summary>
/// A thread's own memo for one country's non-local routes: one value per province, stamped with the scope's
/// generation. From its first lookup on it stands in for the game's memo map, which has to be empty then; a map
/// that is not, or a province beyond its room, turns it off for the rest of the scope.
/// </summary>
internal sealed unsafe partial class SupplyMemo
{
    internal sealed class Memo
    {
        internal const int Least = 32768, Most = 65536;

        [ThreadStatic] internal static Memo? Thread;

        private uint[] _stamps = [];
        private long[] _values = [];
        private uint _capacity, _generation;
        private uint _depth;
        private bool _off;
        private byte* _map;

        /// <summary>
        /// One scope deeper. The outermost makes room for <paramref name="provinces"/> provinces (32768 at least,
        /// 65536 at most) and starts a new generation; false when there was no room, which turns the memo off.
        /// </summary>
        internal bool Enter(uint provinces)
        {
            if (++_depth != 1) return true;
            _map = null;
            _off = false;
            provinces = Math.Clamp(provinces, Least, Most);
            if (_capacity < provinces)
            {
                try { _stamps = new uint[provinces]; _values = new long[provinces]; }
                catch (OutOfMemoryException) { _stamps = []; _values = []; _capacity = _generation = 0; _off = true; return false; }
                _capacity = provinces;
                _generation = 1;
            }
            else if (++_generation == 0)
            {
                Array.Clear(_stamps);
                _generation = 1;
            }
            return true;
        }

        /// <summary>One scope ended: the outermost lets go of its map.</summary>
        internal void Leave()
        {
            if (_depth == 0) return;
            if (_depth == 1)
            {
                _map = null;
                _off = false;
            }
            _depth--;
        }

        /// <summary>
        /// The province's place in the memo, made with the sentinel when it is not there yet; false when the memo is
        /// not in use for this map. The first map binds the memo, and has to be empty.
        /// </summary>
        internal bool TryLookup(byte* map, uint province, out int place)
        {
            place = 0;
            if (map == null || _depth != 1 || _off) return false;
            if (_map == null)
            {
                if (*(int*)(map + 0x10) != 0 || *(int*)(map + 0x14) != 0) return Off();
                _map = map;
            }
            else if (_map != map) return false;
            if (province >= _capacity) return Off();
            place = (int)province;
            if (_stamps[place] == _generation) return true;
            _stamps[place] = _generation;
            _values[place] = Sentinel;
            return true;
        }

        /// <summary>Off for the rest of the scope.</summary>
        private bool Off()
        {
            _off = true;
            return false;
        }

        /// <summary>The province's value when the memo holds one that is not the sentinel.</summary>
        internal bool TryProbe(byte* map, uint province, out long value)
        {
            value = 0;
            if (map == null || _depth != 1 || _off || _map != map || province >= _capacity || _stamps[province] != _generation) return false;
            value = _values[province];
            return value != Sentinel;
        }

        internal ref long Value(int place) => ref _values[place];
    }
}
