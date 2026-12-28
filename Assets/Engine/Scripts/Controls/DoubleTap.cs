namespace Engine.Scripts.Controls{
    /// <summary>
    ///     Tells the quick double tap that switches something off from a key that is held or tapped now and then (DEC-1248).
    ///     It gets every press and release of the key, with their times in seconds. A press that switched something is part
    ///     of no other pair, so the next switch takes two new taps.
    /// </summary>
    public struct DoubleTap{
        /// <summary>The longest time from one press to the next.</summary>
        public const double Apart = 0.35;

        /// <summary>The longest time a key is down in a tap.</summary>
        public const double Tap = 0.2;

        private double _before, _last;
        private double? _switched;

        /// <summary>Neither of the last two presses has switched anything yet.</summary>
        public readonly bool IsNew => !(_before <= _switched);

        public void Press(double time){
            _before = _last;
            _last = time;
        }

        /// <summary>Whether the key that is released now was tapped twice in quick succession.</summary>
        public readonly bool EndsWith(double release){
            return IsNew && _last - _before <= Apart && release - _last <= Tap;
        }

        /// <summary>The last two presses have switched something.</summary>
        public void Use(){
            _switched = _last;
        }
    }
}
