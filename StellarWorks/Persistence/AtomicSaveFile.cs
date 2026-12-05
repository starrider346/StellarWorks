using System.Text;

namespace StellarWorks.Persistence
{
    internal sealed class AtomicSaveFile : IDisposable
    {
        private readonly string _destination;
        private readonly string _temporary;
        private readonly FileStream _stream;

        internal AtomicSaveFile(string destination, Encoding encoding)
        {
            _destination = Path.GetFullPath(destination);
            _temporary = Path.Combine(Path.GetDirectoryName(_destination)!, $".stellarworks-{Guid.NewGuid():N}.tmp");
            _stream = new FileStream(_temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                Writer = new StreamWriter(_stream, encoding, bufferSize: 4096, leaveOpen: true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal StreamWriter Writer { get; }

        internal void Publish()
        {
            Writer.Dispose();
            _stream.Flush(flushToDisk: true);
            _stream.Dispose();
            if (File.Exists(_destination))
            {
                File.Replace(_temporary, _destination, null);
            }
            else
            {
                File.Move(_temporary, _destination);
            }
        }

        public void Dispose()
        {
            _stream.Dispose();
            File.Delete(_temporary);
        }
    }
}
