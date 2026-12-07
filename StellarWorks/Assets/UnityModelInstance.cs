using StellarWorks.Game.Assets;
using UnityEngine;

namespace StellarWorks.Assets
{
    /// <summary>Owns the Unity objects and resources of an instantiated model.</summary>
    public sealed class UnityModelInstance : IDisposable
    {
        private readonly UnityModels _models = new();
        private readonly int _gameThread = Environment.CurrentManagedThreadId;
        private bool _disposed;

        internal UnityModelInstance(ModelAsset model, Transform parent)
        {
            Root = new GameObject(model.Reference.Path).transform;
            Root.SetParent(parent, false);
            try
            {
                _models.Instantiate(model, Root, System.Numerics.Matrix4x4.Identity);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Gets the root transform created for the instance.</summary>
        public Transform Root { get; }

        /// <summary>Destroys the instance's Unity objects and releases its rendering resources.</summary>
        /// <exception cref="InvalidOperationException">The call is on a thread other than the game thread.</exception>
        public void Dispose()
        {
            if (Environment.CurrentManagedThreadId != _gameThread)
            {
                throw new InvalidOperationException("Dispose Unity model instances on the game thread.");
            }
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (Root != null)
            {
                UnityEngine.Object.Destroy(Root.gameObject);
            }
            _models.Dispose();
        }
    }
}
