namespace Engine.Scripts.Utils{
    /// <summary>
    ///     The pace of a button that acts at once when it goes down and then again and again while it is held. Every press
    ///     gets its try, also one released before the next frame. After the first action the pause can be longer, so that a
    ///     slow click stays one action. It acts at most once per frame and catches nothing up
    ///     after a long frame; apart from that the pace does not depend on the frame rate.
    /// </summary>
    public sealed class HeldButton{
        private readonly double _interval, _first;

        // The button went down and has not had its try yet
        private bool _pressed;
        private double _next;

        /// <param name="interval">Seconds from one action to the next while the button is held.</param>
        /// <param name="first">Seconds from the first action of a press to its second; the same as the others when left out.</param>
        public HeldButton(double interval, double first = 0){
            _interval = interval;
            _first = first > 0 ? first : interval;
        }

        /// <summary>The button is down.</summary>
        public bool Held{ get; private set; }

        /// <summary>This press has acted at least once.</summary>
        public bool Acted{ get; private set; }

        /// <summary>The button goes down: a new press, which owes nothing to the one before.</summary>
        public void Press(){
            Held = _pressed = true;
            Acted = false;
        }

        /// <summary>The button goes up. A press that has not had its try yet still gets it.</summary>
        public void Release(){
            Held = false;
        }

        /// <summary>Forgets the press, as if the button had never gone down.</summary>
        public void Cancel(){
            Held = _pressed = false;
        }

        /// <summary>
        ///     True when the button wants to act in this frame; answer with <see cref="Tried" />. A held button that has not
        ///     found anything to act on yet, or not since its interval passed, asks every frame.
        /// </summary>
        /// <param name="now">The time of this frame in seconds.</param>
        public bool Due(double now){
            return _pressed || (Held && (!Acted || now >= _next));
        }

        /// <summary>Ends a try that <see cref="Due" /> asked for.</summary>
        /// <param name="acted">False when there was nothing to act on: a held button tries again in the next frame.</param>
        /// <param name="now">The time of this frame in seconds.</param>
        /// <param name="frameTime">The length of this frame in seconds.</param>
        public void Tried(bool acted, double now, double frameTime){
            _pressed = false;
            if (!acted) return;
            // The frame that acts is a little late; the next action makes up for that, so that the pace holds at every
            // frame rate. Time spent without a target, or in a long frame, is not made up for
            double late = Acted ? now - _next : 0;
            _next = now + (Acted ? _interval : _first) - (late < frameTime && late < _interval * 0.5 ? late : 0);
            Acted = true;
        }
    }
}
