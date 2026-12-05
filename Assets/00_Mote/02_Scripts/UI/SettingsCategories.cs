using System;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Components;
using UnityEngine.UI;

namespace Mote.UI
{
    public sealed class SettingsCategories : MonoBehaviour
    {
        [Serializable] private sealed class Category
        {
            public Button button;
            public Toggle selection;
            public GameObject[] content;
            public LocalizedString localizedTitle;
            public UiVisualState visual;
        }
        [SerializeField] private Category[] categories;
        [SerializeField] private UiPanelReveal reveal;
        [SerializeField] private LocalizeStringEvent heading;
        [SerializeField] private Animator panelAnimator;
        private static readonly int SelectedTab = Animator.StringToHash("SelectedTab");
        private int current;
        private void Awake()
        {
            for(int i=0;i<categories.Length;i++)
            {
                int index=i;
                categories[i].button.onClick.AddListener(()=>Select(index));
            }
        }
        private void OnEnable() => Show(current);
        private void OnDisable()
        {
            foreach(var category in categories)category.selection.SetIsOnWithoutNotify(false);
        }
        private void Select(int index)
        {
            bool changed=current!=index;
            current=index;
            Show(index);
            if(changed && !reveal.IsLeaving)reveal.ReplayState("Refresh0");
        }
        private void Show(int index)
        {
            panelAnimator.SetFloat(SelectedTab, index);
            heading.StringReference = categories[index].localizedTitle;
            for(int i=0;i<categories.Length;i++)
            {
                categories[i].selection.SetIsOnWithoutNotify(i==index);
                categories[i].visual.SetActiveState(i==index);
                foreach(var item in categories[i].content)item.SetActive(i==index);
            }
        }
    }
}
