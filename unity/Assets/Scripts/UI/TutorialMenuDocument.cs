// Copyright 2024 NewMedia Centre - Delft University of Technology  
//   
// Licensed under the Apache License, Version 2.0 (the "License");  
// you may not use this file except in compliance with the License.  
// You may obtain a copy of the License at  
//   
//     http://www.apache.org/licenses/LICENSE-2.0  
//   
// Unless required by applicable law or agreed to in writing, software  
// distributed under the License is distributed on an "AS IS" BASIS,  
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.  
// See the License for the specific language governing permissions and  
// limitations under the License.  
  
using System.Collections;  
using System.Collections.Generic;  
using System.Linq;  
using Schema.Socket.Index;
using UnityEngine;  
using UnityEngine.UIElements;  
  
/// <summary>
/// The Tutorial page: chapters with sections on the left, the chosen section on the right. It shows the recorded UR
/// tutorials, or the hands-on lessons of a lab that has them (a lesson is a chapter, its steps are the sections).
/// </summary>
public class TutorialMenuDocument : MonoBehaviour  
{  
    public UIDocument tutorialMenuDocument;  
    public List<ChapterData> chapterData;  
    private VisualElement _chapterGroup;  
    private Label _sectionTitle;  
    private Label _sectionDescription;  
    private Button _startLessonButton;  
    private Button _returnButton;  

    // The chosen lesson step; no lesson when the page shows the recorded tutorials.
    private Lesson _lesson;
    private int _lessonStep;
    private bool _starting;
  
    public void OnEnable()  
    {  
        _chapterGroup = tutorialMenuDocument.rootVisualElement.Q<VisualElement>("ChapterGroup");  
        _sectionTitle = tutorialMenuDocument.rootVisualElement.Q<Label>("SectionTitle");  
        _sectionDescription = tutorialMenuDocument.rootVisualElement.Q<Label>("SectionDescription");  
        _startLessonButton = tutorialMenuDocument.rootVisualElement.Q<Button>("StartLessonButton");  
        _returnButton = tutorialMenuDocument.rootVisualElement.Q<Button>("ReturnButton");  
  
        if (_chapterGroup == null || _sectionTitle == null || _sectionDescription == null ||  
            _startLessonButton == null || _returnButton == null)  
        {  
            Debug.LogError("TutorialMenuDocument: One or more UI elements are not found.");  
            return;  
        }  
  
        _startLessonButton.clicked += OnStartLessonButtonClicked;  
        _returnButton.clicked += OnReturnButtonClicked;  
  
        _chapterGroup.Clear(); // Clear previous elements to avoid duplication  
        _lesson = null;
        _startLessonButton.SetEnabled(!_starting);
        _startLessonButton.text = LessonRunner.Available ? "Go to this step" : "Start Tutorial";

        var lab = GlobalClient.Instance != null ? GlobalClient.Instance.SelectedLab : null;
        if (lab != null && lab.HasLessons)
        {
            ShowLessons(lab);
            return;
        }

        // The page may still show a lesson of another lab.
        var selected = MenuController.Instance.currentSelectedSection;
        ShowSection(selected != null ? selected.title : "Choose a section",
            selected != null ? selected.description : "");
  
        var number = 0;
        foreach (var chapterData in chapterData)  
        {  
            number++;
            var part = 0;
            var chapter = AddChapter($"{number}. {chapterData.chapterName}");
  
            foreach (var sectionData in chapterData.sections)  
            {  
                var toggle = AddSection(chapter, $"{number}.{++part} {sectionData.title}", sectionData.completed, () =>
                {
                    MenuController.Instance.OnChapterSelected?.Invoke(chapterData);
                    MenuController.Instance.OnSectionSelected?.Invoke(sectionData);
                    ShowSection(sectionData.title, sectionData.description);
                });

                toggle.RegisterValueChangedCallback(evt =>  
                {  
                    sectionData.completed = evt.newValue;  
                    UpdateProgressBar();  
                });  
            }  
        }  
  
        UpdateProgressBar();  
    }  

    private VisualElement AddChapter(string title)
    {
        var chapter = Resources.Load<VisualTreeAsset>("TutorialMenu/ChapterFoldout").CloneTree();
        chapter.Q<Foldout>("ChapterFoldout").text = title;
        _chapterGroup.Add(chapter);
        return chapter.Q<VisualElement>("unity-content");
    }

    private static Toggle AddSection(VisualElement chapter, string title, bool completed, System.Action onClick)
    {
        var section = Resources.Load<VisualTreeAsset>("TutorialMenu/SectionButton").CloneTree();
        var button = section.Q<Button>("SectionButton");
        var toggle = button.Q<Toggle>("SectionToggle");
        section.Q<Label>("SectionButtonLabel").text = title;
        toggle.value = completed;
        button.clicked += onClick;
        chapter.Add(section);
        return toggle;
    }

    private void ShowSection(string title, string description)
    {
        _sectionTitle.text = title;
        _sectionDescription.text = description;
    }

    private void ShowLessons(LabDefinition lab)
    {
        int completed = 0, total = 0, number = 0;
        foreach (var id in lab.lessons)
        {
            var lesson = Lesson.Find(id);
            if (lesson == null)
            {
                Debug.LogWarning($"TutorialMenuDocument: there is no lesson '{id}'.");
                continue;
            }

            number++; // of the lesson, from the order in the lab
            var chapter = AddChapter($"{number}. {lesson.Title}");
            for (var i = 0; i < lesson.Steps.Count; i++)
            {
                var step = i;
                var done = LessonProgress.IsDone(lesson, step);
                AddSection(chapter, $"{number}.{step + 1} {lesson.Steps[step].Title}", done, () => ChooseStep(lesson, step));
                total++;
                if (done) completed++;
            }

            // Ready to go on where the student was: in the first lesson that is not finished, else in the first one.
            var last = LessonProgress.LastStep(lesson);
            var unfinished = last < lesson.Steps.Count;
            if (_lesson == null || (unfinished && LessonProgress.LastStep(_lesson) >= _lesson.Steps.Count))
                ChooseStep(lesson, unfinished ? last : 0);
        }

        ShowProgress(completed, total);
    }

    private void ChooseStep(Lesson lesson, int step)
    {
        if (_starting) return;
        _lesson = lesson;
        _lessonStep = step;
        ShowSection(lesson.Steps[step].Title, lesson.Steps[step].Summary);
    }

    /// <summary>
    /// Opens the chosen lesson step: on the virtual robot the student works with, else on a new one of their own.
    /// </summary>
    private async void StartLesson()
    {
        if (_starting) return;
        if (LessonRunner.Available)
        {
            LessonRunner.Current.GoTo(_lesson.Id, _lessonStep);
            MenuController.Instance.HideMenu();
            return;
        }

        var lab = GlobalClient.Instance.SelectedLab;
        if (lab.virtualModel != "franka_research_3")
        {
            Debug.LogWarning($"TutorialMenuDocument: no simulator for model '{lab.virtualModel}'.");
            return;
        }

        var (lesson, step) = (_lesson, _lessonStep);
        _starting = true;
        _startLessonButton.SetEnabled(false);
        _sectionDescription.text = "Starting your robot for the lesson...";
        var success = await GlobalClient.Instance.RequestVirtualRobot(VirtualRobotModelEnum.FrankaResearch3);
        _starting = false;
        if (this == null) return;

        _startLessonButton.SetEnabled(true);
        if (!success)
        {
            _sectionDescription.text = GlobalClient.Instance.LastVirtualRobotError ?? "The lesson could not start.";
            return;
        }

        LessonRunner.Request(lesson.Id, step);
        StartCoroutine(Utility.LoadSceneCoroutine("Scenes/Session"));
        MenuController.Instance.HideMenu();
    }
  
    private void OnReturnButtonClicked()  
    {  
        MenuController.Instance.ChangeMenu(MenuName.Main);  
    }  
  
    private void OnDisable()  
    {  
        if (_startLessonButton != null)  
            _startLessonButton.clicked -= OnStartLessonButtonClicked;  
          
        if (_returnButton != null)  
            _returnButton.clicked -= OnReturnButtonClicked;  
    }  
  
    private void OnStartLessonButtonClicked()  
    {  
        if (_lesson != null)
        {
            StartLesson();
        }
        else if (MenuController.Instance.currentSelectedSection != null)  
        {  
            StartCoroutine(LoadTutorialSceneAndChangeMenu());  
        }  
    }  
  
    private IEnumerator LoadTutorialSceneAndChangeMenu()  
    {  
        yield return StartCoroutine(Utility.LoadSceneCoroutine("Tutorial"));  
  
        // Change the menu to Playback after the scene has loaded  
        MenuController.Instance.ChangeMenu(MenuName.Playback);  
    }  
  
    private void UpdateProgressBar()  
    {  
        // Find the total number of sections and the number of completed sections  
        ShowProgress(chapterData.Sum(chapter => chapter.sections.Count(section => section.completed)),
            chapterData.Sum(chapter => chapter.sections.Count));
    }

    private void ShowProgress(int completedSections, int totalSections)
    {
        var progressBar = tutorialMenuDocument.rootVisualElement.Q<ProgressBar>("ChapterProgress");  
        if (progressBar != null)  
        {  
            var progressValue = totalSections > 0 ? 100f * completedSections / totalSections : 0;  
            progressBar.value = progressValue;  
            progressBar.title = $"{completedSections}/{totalSections} Sections Completed";  
  
            // Set visibility based on progress value  
            progressBar.style.display = progressValue == 0 ? DisplayStyle.None : DisplayStyle.Flex;  
        }  
    }  
}