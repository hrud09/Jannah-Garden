/// <summary>
/// Every Dhikr zone the Pegasus can fly to, in the order the zone picker shows them.
///
/// To add a zone: add it to <see cref="CloudIslandTravel.Zone"/>, add an entry here (name, blurb, preview,
/// scene root), teach <see cref="CloudIslandTravel"/> where to land in it, and capture its preview with
/// Tools > Environment > Dhikr Zones > Capture Previews. The picker lays out however many entries there are.
/// </summary>
public static class DhikrZoneCatalog
{
    public sealed class Entry
    {
        public readonly CloudIslandTravel.Zone Zone;
        public readonly string NameKey, NameFallback;
        public readonly string BlurbKey, BlurbFallback;
        /// <summary>Sprite path under a Resources folder.</summary>
        public readonly string Preview;
        /// <summary>The zone's root object in the scene.</summary>
        public readonly string RootName;

        public Entry(CloudIslandTravel.Zone zone, string nameKey, string nameFallback,
                     string blurbKey, string blurbFallback, string preview, string rootName)
        {
            Zone = zone;
            NameKey = nameKey;
            NameFallback = nameFallback;
            BlurbKey = blurbKey;
            BlurbFallback = blurbFallback;
            Preview = preview;
            RootName = rootName;
        }

        public string Name => LocalizationManager.Tr(NameKey, NameFallback);
        public string Blurb => LocalizationManager.Tr(BlurbKey, BlurbFallback);

        /// <summary>False when the zone's scene root is missing, so the picker shows it as coming soon.</summary>
        public bool IsAvailable => DhikrZoneVisibility.RootOf(Zone) != null;
    }

    public const string PreviewFolder = "DhikrZonePreviews";

    public static readonly Entry[] All =
    {
        new Entry(CloudIslandTravel.Zone.Zone1,
                  "dhikr_zone.banner", "Dhikr Zone 1",
                  "dhikr_zone.zone1_blurb", "Floating cloud islands with blossom trees, rope bridges and waterfalls.",
                  PreviewFolder + "/Zone1", DhikrZoneVisibility.RootName),
        new Entry(CloudIslandTravel.Zone.Zone2,
                  "dhikr_zone2.banner", "Dhikr Zone 2",
                  "dhikr_zone.zone2_blurb", "Glowing trees on floating islands, with a waterfall, a lake and rope bridges.",
                  PreviewFolder + "/Zone2", DhikrZoneVisibility.Zone2RootName),
    };
}
