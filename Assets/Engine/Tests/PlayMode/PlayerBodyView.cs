using System;
using System.Reflection;
using Engine.Scripts.World.Collision;
using NUnit.Framework;
using UnityEngine;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The player's body (<c>Player.PlayerBody</c>) for the tests; it lives in the game assembly, so it is reached by
    ///     name.
    /// </summary>
    internal sealed class PlayerBodyView{
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Component _body;

        public PlayerBodyView(Component player){
            _body = player.GetComponent("PlayerBody");
            Assert.IsNotNull(_body, "PlayerBody on the player");
        }

        /// <summary>Blocks stop the player and it can move.</summary>
        public bool Solid => (bool)Get("Solid");

        public bool Grounded => (bool)Get("Grounded");
        public bool Sneaking => (bool)Get("Sneaking");
        public bool Swims => (bool)Get("Swims");
        public bool Lies => Get("Stance").ToString() == "Lying";
        public Vector3 Feet => (Vector3)Get("Feet");
        public BodyBox Box => (BodyBox)Get("Box");

        public void MoveTo(Vector3 position) => Call("MoveTo", position);
        public void MoveFeetTo(Vector3 feet) => Call("MoveFeetTo", feet);
        public void Walk(Vector2 speed, bool jump, float time, bool holdEdges = false) => Call("Walk", speed, jump, 1.25f, -25f, time, holdEdges);
        public void WalkOrSwim(Vector2 speed, bool jump, float time, BodySwim swim) => Call("WalkOrSwim", speed, jump, 1.25f, -25f, time, false, swim);
        public bool Sneak(bool sneak) => (bool)Call("Sneak", sneak);

        private object Get(string property){
            PropertyInfo info = _body.GetType().GetProperty(property, Members);
            Assert.IsNotNull(info, $"PlayerBody.{property}");
            return info.GetValue(_body);
        }

        private object Call(string method, params object[] arguments){
            MethodInfo info = _body.GetType().GetMethod(method, Members);
            Assert.IsNotNull(info, $"PlayerBody.{method}");
            try{
                return info.Invoke(_body, arguments);
            }
            catch (TargetInvocationException e){
                throw e.InnerException ?? (Exception)e;
            }
        }
    }
}
