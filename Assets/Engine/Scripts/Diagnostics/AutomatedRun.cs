using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Diagnostics{
    /// <summary>
    ///     True while a measurement run or a test drives the engine. The player's saved choices (draw distance,
    ///     frame cap) are then not applied, so the run builds the world it asks for and keeps the frame cap it set.
    ///     Set before the game scene loads and kept for the rest of the play session.
    /// </summary>
    public static class AutomatedRun{
        /// <summary>A measurement run or a test drives the engine; the player's saved choices stay unused.</summary>
        public static bool Active{ get; set; }

        /// <summary>
        ///     Runs a coroutine with the ones it yields; an exception ends it and goes to <paramref name="failed" />, where
        ///     Unity would drop the coroutine and let the player run on for ever.
        /// </summary>
        public static IEnumerator Guarded(IEnumerator run, Action<Exception> failed){
            Stack<IEnumerator> open = new();
            open.Push(run);
            while (open.Count > 0){
                object next;
                try{
                    if (!open.Peek().MoveNext()){
                        open.Pop();
                        continue;
                    }

                    next = open.Peek().Current;
                }
                catch (Exception e){
                    Debug.LogException(e);
                    failed(e);
                    yield break;
                }

                if (next is IEnumerator inner) open.Push(inner);
                else yield return next;
            }
        }
    }
}
