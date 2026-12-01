using System.Collections.Generic;

namespace Mote.Planet
{
    internal sealed class PlanetSocialModel
    {
        internal PlanetData OwnPlanet;
        internal SocialProfile[] SearchResults;
        internal Dictionary<string, SocialProfile> Profiles = new();
        internal Dictionary<string, Conversation> Conversations = new();
        internal readonly Dictionary<string, ChatEntry[]> Messages = new();
        internal readonly HashSet<string> NotifiedRequests = new();
        internal readonly MessageOutbox ChatOutbox = new();
    }
}
