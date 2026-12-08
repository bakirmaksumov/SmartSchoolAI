namespace SmartSchoolAI.Services;

/// <summary>One step of a "Show me how" demo.</summary>
/// <param name="Target">CSS selector of the element shown (the first match is framed).</param>
/// <param name="Kind">content (yellow frame) · action (a button to press, red frame) · press (a red frame, then the button is pressed on the page: the page moves on as it would for the student) · fill (text typed live) · choose (an option picked).</param>
/// <param name="Value">For fill: the text typed. For choose: the option's value.</param>
/// <param name="Modal">The dialog that is open during this step, if any.</param>
/// <param name="Covers">The same kind of control on every question (CSS selector list): the step shows one of them,
/// e.g. the answer box of question 2 stands for the answer box of each question. Used by the coverage check.</param>
public sealed record SimulatorStep(string Target, string Kind, string Caption, string? Value = null, string? Modal = null, string? Covers = null);

/// <summary>A page's demo, and the controls on the real page it does not show (each with why).</summary>
public sealed record SimulatorScript(string Page, IReadOnlyList<SimulatorStep> Steps, IReadOnlyDictionary<string, string> Skipped);

/// <summary>
/// The scripts of the student "Show me how" demos. RULE: whenever a control on a covered page (Student/Index,
/// Student/Classes, Student/Assignments, Student/TakeAssignment, the Join a class dialog) is added, renamed or removed, its script here and
/// the sample data in <see cref="StudentSimulatorSamples"/> change in the same commit. The E2E coverage check
/// (E2E/tests/student-simulator.spec.ts) fails on a control that is neither shown by a step (its Target or Covers)
/// nor listed in Skipped.
/// </summary>
public static class StudentSimulatorScripts
{
    public static readonly IReadOnlyList<string> Pages = new[] { "my-work", "classes", "class-assignments", "take-assignment" };

    /// <summary>Not shown on any page, and why.</summary>
    private static readonly Dictionary<string, string> Everywhere = new()
    {
        [".student-simulator-launch"] = "the Show me how button itself",
        [".alert [data-bs-dismiss=\"alert\"]"] = "closes a one-off message",
        [".modal [data-bs-dismiss=\"modal\"]"] = "Cancel / close a dialog: nothing to show"
    };

    private static SimulatorStep[] JoinClass(string page) => new SimulatorStep[]
    {
        new("#joinClassButton", "action", "When your teacher gives you an invite code, press Join a class."),
        new("#inviteCode", "fill", "Type the 6-character code exactly as your teacher wrote it.", Value: "ALG9F2", Modal: "#joinClassModal"),
        new("#joinClassSubmit", "action", page == "my-work"
            ? "Press Join Class. The class then appears under My classes, with its work in your list."
            : "Press Join Class. The class then appears here as a new card.", Modal: "#joinClassModal")
    };

    public static SimulatorScript? For(string page) => page switch
    {
        "my-work" => new SimulatorScript(page, new SimulatorStep[]
        {
            new("#nextUp", "content", "Start with “Next up”: the one piece of work to do now."),
            new("#nextUpAction", "action", "Press this button to carry on where you stopped."),
            new("#workTabs", "content", "To do, Submitted and Feedback sort your work by where it is."),
            new("#classFilter", "choose", "Pick a class to see only its work.", Value: StudentSimulatorSamples.AlgebraClassId.ToString()),
            new("#workList", "content", "Each assignment shows its status, its deadline and a button for what to do next."),
            new("#recentFeedback", "content", "Your latest marks and your average score are collected here."),
            new("#myClasses", "content", "The classes you have joined. Open one to see all its assignments."),
        }.Concat(JoinClass(page)).ToArray(), With(new()
        {
            ["#noClasses"] = "shown only to a student with no class yet; the demo shows the full page"
        })),

        "classes" => new SimulatorScript(page, new SimulatorStep[]
        {
            new("#studentClassesHeader", "content", "This page gathers the classes you have joined."),
            new("[data-class-card]", "content", "Each card shows the subject, grade, teacher and how much of the work you have handed in."),
            new("[data-class-card] [data-open-class]", "action", "Press Open Course Assignments to see every assignment of that class."),
        }.Concat(JoinClass(page)).ToArray(), With(new()
        {
            ["#noClasses"] = "shown only to a student with no class yet; the demo shows the full page"
        })),

        "class-assignments" => new SimulatorScript(page, new SimulatorStep[]
        {
            new("#classAssignmentsHeader", "content", "This is the list of assignments for one class."),
            new("#classWork", "content", "Every assignment of the class, with its status and deadline."),
            new("#classWork [data-primary]", "action", "Press the button on an assignment to start it, carry on, or see your marks."),
            new("#backToMyWork", "action", "This takes you back to My work, showing only this class."),
        }, With(new())),

        "take-assignment" => new SimulatorScript(page, new SimulatorStep[]
        {
            new("#takeAssignmentHeader", "content", "The assignment, which attempt this is and how many questions. Focus Mode hides everything else on the screen."),
            new("#myDue", "content", "When the work is due."),
            new(".question-nav", "content", "One button per question. Answered questions are marked, so you can see what is left."),
            new("#qtext_0", "content", "Read the question carefully before you answer.", Covers: ".question-title"),
            new(".question-panel[data-qindex=\"0\"] .option-card[data-value=\"B\"]", "press", "Click the answer you choose. Your answers are saved as you go.", Covers: ".option-card"),
            new("#nextBtn", "press", "Press Next for the next question.", Covers: "#bottomNextBtn, #bottomPrevBtn"),
            new("math-field[data-qkey=\"q_1\"]", "fill", "Type your answer in the box. The buttons above it add maths symbols.", Value: "6",
                Covers: "math-field.answer-textarea, .math-toolbar"),
            new("#workToggle_1", "press", "Turn on Show your work, so your teacher sees how you solved it.", Covers: ".work-toggle"),
            new(".type-steps-list[data-qindex=\"1\"] .hw-step-row:nth-child(1) .type-step-input", "fill", "Write your working one step per line.", Value: "2x = 17 - 5",
                Covers: ".type-step-input, .work-textarea"),
            new(".type-step-add[data-qindex=\"1\"]", "press", "Press Add step for the next line.", Covers: ".type-step-add"),
            new(".type-steps-list[data-qindex=\"1\"] .hw-step-row:nth-child(2) .type-step-input", "fill", "Then finish the working.", Value: "x = 12 / 2 = 6"),
            new(".question-panel[data-qindex=\"1\"] .work-tab-btn[data-work-tab=\"upload\"]", "press", "Worked it out on paper? You can upload a photo of your working instead.", Covers: ".work-tab-btn"),
            new("[data-hw-open][data-qindex=\"1\"]", "action", "This opens your camera or your files. The AI then reads your working step by step.", Covers: "[data-hw-open]"),
            new("#openTutorialBtn", "action", "Stuck? Tutorial opens the AI Tutor, which helps you think it through without giving the answer away.",
                Covers: ".check-tutor-nudge button"),
            new("#backToMyWork", "action", "My work takes you back. What you have answered stays saved for later.", Covers: "a.btn[href=\"/Student\"]"),
            new("#submitBtn", "press", "When your answers are ready, press Submit Assignment."),
            new("#submitConfirmModal .modal-body", "content", "Check the summary: it tells you if anything is still missing.", Modal: "#submitConfirmModal"),
            new("#confirmSubmitBtn", "action", "Press Submit assignment to hand in. Your answers are then locked and marked, and you see your result.", Modal: "#submitConfirmModal"),
        }, With(new()
        {
            ["#hwModal"] = "the photo dialog: reading a photo needs the AI, which the demo never calls",
            ["#tutorialPanel, #tutorialOverlay"] = "the AI Tutor chat: needs the AI",
            ["#waitingGameModal"] = "the game shown while the AI checks work",
            [".check-answer-btn, .type-step-check"] = "Check answer / Check my work: classroom practice only; the server marks the answer",
            ["#reportProblemModal, .type-step-report"] = "Report a problem sends a message to the teacher",
            [".type-step-del"] = "deletes a step of working",
            ["#otherTabWarning"] = "shown only when the same work is open in another tab"
        })),

        _ => null
    };

    private static Dictionary<string, string> With(Dictionary<string, string> own)
    {
        foreach (var (selector, why) in Everywhere) own[selector] = why;
        return own;
    }
}
