using Engine.Scripts.Render;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     <see cref="ICommandClock" /> over a <see cref="DayNightCycle" />: freezing sets its speed to 0 and running
    ///     gives the speed back.
    /// </summary>
    public sealed class DayNightClock : ICommandClock{
        /// <summary>Hours per second after "time run" when the clock stood still from the start (a 20-minute day).</summary>
        public const float DefaultSpeed = 0.02f;

        private readonly DayNightCycle _cycle;
        private float _runSpeed = DefaultSpeed;

        public DayNightClock(DayNightCycle cycle){
            _cycle = cycle;
        }

        public float TimeOfDay{
            get => _cycle ? _cycle.TimeOfDay : 0f;
            set{
                if (_cycle) _cycle.TimeOfDay = value;
            }
        }

        public bool Frozen{
            get => !_cycle || _cycle.Speed <= 0f;
            set{
                if (!_cycle || value == Frozen) return;
                if (value){
                    _runSpeed = _cycle.Speed;
                    _cycle.Speed = 0f;
                }
                else{
                    _cycle.Speed = _runSpeed > 0f ? _runSpeed : DefaultSpeed;
                }
            }
        }
    }
}
