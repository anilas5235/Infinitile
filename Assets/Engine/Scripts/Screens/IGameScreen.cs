using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Screens{
    /// <summary>The window of the game and the monitors, as the system has them now.</summary>
    public interface IGameScreen{
        /// <summary>The system knows exclusive full screen.</summary>
        bool HasExclusive{ get; }

        WindowMode Mode{ get; }

        /// <summary>The size of the picture in pixels.</summary>
        Vector2Int Size{ get; }

        /// <summary>The window's top left corner on its monitor.</summary>
        Vector2Int Position{ get; }

        /// <summary>The size the window's monitor has now; quick to ask, to notice another monitor.</summary>
        Vector2Int Desktop{ get; }

        /// <summary>A move goes on over several frames.</summary>
        bool Moving{ get; }

        /// <summary>Lists the monitors and returns the index of the one the window is on.</summary>
        int Monitors(List<MonitorInfo> into);

        /// <summary>The sizes a monitor supports; nothing when the system tells them only for the window's own monitor.</summary>
        void Sizes(int monitor, bool current, List<Vector2Int> into);

        /// <summary>Moves the window to a monitor. In full screen it then fills that one.</summary>
        void Move(int monitor, Vector2Int position);

        /// <summary>Changes the mode and the size at the end of the frame.</summary>
        void Set(WindowMode mode, Vector2Int size);
    }
}
