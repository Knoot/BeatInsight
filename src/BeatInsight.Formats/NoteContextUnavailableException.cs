using System;

namespace BeatInsight.Formats;

// Removing wall processing cannot recover notes from this validated refusal.
internal sealed class NoteContextUnavailableException : NotSupportedException
{
    internal NoteContextUnavailableException(string message):base(message){}
}
