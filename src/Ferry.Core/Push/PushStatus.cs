namespace Ferry.Core.Push;

/// <summary>One PS5 site's push state, as the card and the log show it.</summary>
public enum PushStatus { Off, AllSent, Pushing, Offline, NotAnswering, LoginRefused, TargetProblem }
