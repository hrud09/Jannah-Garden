using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// One stone's card in the paving tray: its picture, its name, its price, and the colour it will be
/// laid in.
///
/// <para>It holds references, not behaviour. The card is built once by the editor builder and cloned
/// per tile type by <see cref="RoadPavingUI"/>, which is the only thing that writes to it — a card
/// that decided anything for itself would be a second place for the rules to live.</para>
/// </summary>
public class RoadTileCard : MonoBehaviour
{
    [Header("Body")]
    [Tooltip("The baked tile icon. Tinted to the card's chosen swatch, which is why it is baked white.")]
    public Image icon;

    public TMP_Text nameLabel;
    public TMP_Text costLabel;

    [Header("Selected state")]
    [Tooltip("Gold rim shown on the stone currently in hand. Shown together with the check, never " +
             "colour alone, so the selection survives a dim screen and colour blindness.")]
    public GameObject selectedFrame;

    public GameObject selectedCheck;

    [Header("Colour")]
    [Tooltip("Button that opens the swatch picker for this card.")]
    public Button colorChip;

    [Tooltip("Filled circle on the chip, tinted to the chosen swatch.")]
    public Image colorDot;

    [Tooltip("Name of the chosen swatch, under the dot.")]
    public TMP_Text colorLabel;

    [HideInInspector] public int tileType;
}
