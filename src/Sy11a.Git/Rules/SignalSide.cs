namespace Sy11a.Git.Rules;

// The side of a change a signal file is read at: the head of the change
// or its base (case 0010 R-052, spec C-6).
internal enum SignalSide
{
    Head,
    Base,
}
