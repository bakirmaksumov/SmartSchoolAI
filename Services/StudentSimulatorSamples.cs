using SmartSchoolAI.Models;
using SmartSchoolAI.ViewModels;

namespace SmartSchoolAI.Services;

public static class StudentSimulatorSamples
{
    private static readonly Guid SampleStudentId = Guid.Parse("96e8660e-32d5-4eab-9d6d-5e1ca79baef3");
    public static readonly Guid AlgebraClassId = Guid.Parse("64e4c867-80df-4b6c-9c5e-e1533f04421b");
    private static readonly Guid ScienceClassId = Guid.Parse("23b76993-4a47-4a6b-aa24-79e243921bfc");
    private static readonly Guid TeacherId = Guid.Parse("a85f6e8f-94cb-46f9-8c83-46f2917030cd");
    private static readonly Guid ContinuingAssignmentId = Guid.Parse("64c7b073-df6d-4e51-9d96-c8c1f3a5a01d");
    private static readonly Guid ToStartAssignmentId = Guid.Parse("ad998d7b-ecc8-4ed1-8d01-bbc21e77eebb");
    private static readonly Guid SubmittedAssignmentId = Guid.Parse("120ace4c-d12f-4862-bd11-c054614c8884");
    private static readonly Guid FeedbackAssignmentId = Guid.Parse("c6de3b10-daf3-4c0a-b5cf-86f3ae9c09fa");
    private static readonly Guid SubmittedResultId = Guid.Parse("f31ed810-e5c8-459d-a2ae-8eac2387a520");
    private static readonly Guid FeedbackResultId = Guid.Parse("a679e935-86dd-420a-b86c-f208512be559");

    public static MyWorkViewModel CreateMyWork(DateTime now) => CreateSample(now);

    public static (List<Class> Classes, Dictionary<Guid, StudentResult> SubmittedResults) CreateClasses(DateTime now)
    {
        var sample = CreateSample(now);
        var submittedResults = sample.Work
            .Where(item => item.LatestSubmitted is not null)
            .ToDictionary(item => item.Assignment.Id, item => item.LatestSubmitted!);
        return (sample.Classes, submittedResults);
    }

    public static (Class Class, List<StudentWorkItem> Work) CreateClassAssignments(DateTime now)
    {
        var sample = CreateSample(now);
        var @class = sample.Classes.Single(item => item.Id == AlgebraClassId);
        var work = sample.Work.Where(item => item.ClassId == AlgebraClassId).ToList();
        return (@class, work);
    }

    /// <summary>The homework "Linear equations practice" as the sample student opens it: a choice question and an
    /// equation whose answer is typed and whose working is shown. Nothing is answered yet.</summary>
    public static (Assignment Assignment, List<SmartSchoolAI.Models.Dtos.QuestionDto> Questions) CreateTakeAssignment(DateTime now)
    {
        var sample = CreateSample(now);
        var assignment = sample.Work.Single(item => item.Assignment.Id == ContinuingAssignmentId).Assignment;
        var questions = new List<SmartSchoolAI.Models.Dtos.QuestionDto>
        {
            new()
            {
                Id = "sample-q1", Type = "4", Marks = 1, Difficulty = "Easy",
                Title = "Which value of x makes x + 3 = 7 true?",
                Options = System.Text.Json.JsonSerializer.Serialize(new[] { "3", "4", "7", "10" }), AnswerKey = "B"
            },
            new()
            {
                Id = "sample-q2", Type = "0", Marks = 3, Difficulty = "Medium",
                Title = "Solve 2x + 5 = 17. Show how you found x.", AnswerKey = "6"
            }
        };
        assignment.Questions = System.Text.Json.JsonSerializer.Serialize(questions);
        return (assignment, questions);
    }

    private static MyWorkViewModel CreateSample(DateTime now)
    {
        var teacher = new User { Id = TeacherId, FullName = "Morgan Lee" };
        var algebra = new Class
        {
            Id = AlgebraClassId,
            Name = "Algebra Foundations",
            Subject = "Mathematics",
            GradeLevel = 9,
            Teacher = teacher
        };
        var science = new Class
        {
            Id = ScienceClassId,
            Name = "Science Lab",
            Subject = "Science",
            GradeLevel = 9,
            Teacher = teacher
        };

        var continuing = Assignment(ContinuingAssignmentId, algebra, "Linear equations practice", now.AddDays(2));
        var toStart = Assignment(ToStartAssignmentId, science, "Forces and motion", now.AddDays(4));
        var awaitingFeedback = Assignment(SubmittedAssignmentId, algebra, "Quadratics homework", now.AddDays(-1));
        var feedbackReady = Assignment(FeedbackAssignmentId, science, "Measurement review", now.AddDays(-3));

        var submittedResult = Result(SubmittedResultId, awaitingFeedback, 0, now.AddHours(-2));
        var feedbackResult = Result(FeedbackResultId, feedbackReady, 86, now.AddDays(-1));
        feedbackResult.UpdatedAt = now.AddHours(-20);

        return new MyWorkViewModel
        {
            Now = now,
            Classes = new List<Class> { algebra, science },
            Section = "todo",
            Work = new List<StudentWorkItem>
            {
                new()
                {
                    Assignment = continuing,
                    ClassName = algebra.Name,
                    ClassId = algebra.Id,
                    Due = continuing.Deadline,
                    State = StudentWorkState.InProgress,
                    Draft = new StudentResult { StudentId = SampleStudentId, Assignment = continuing },
                    Primary = new("Continue assignment", $"/Student/TakeAssignment?assignmentId={continuing.Id}", "bx-edit")
                },
                new()
                {
                    Assignment = toStart,
                    ClassName = science.Name,
                    ClassId = science.Id,
                    Due = toStart.Deadline,
                    State = StudentWorkState.ToStart,
                    Primary = new("Start assignment", $"/Student/TakeAssignment?assignmentId={toStart.Id}", "bx-play")
                },
                new()
                {
                    Assignment = awaitingFeedback,
                    ClassName = algebra.Name,
                    ClassId = algebra.Id,
                    Due = awaitingFeedback.Deadline,
                    State = StudentWorkState.Submitted,
                    Waiting = "marking",
                    LatestSubmitted = submittedResult,
                    SubmittedCount = 1,
                    Primary = new("View submission", $"/Student/AssignmentResult?assignmentId={awaitingFeedback.Id}&resultId={submittedResult.Id}", "bx-file")
                },
                new()
                {
                    Assignment = feedbackReady,
                    ClassName = science.Name,
                    ClassId = science.Id,
                    Due = feedbackReady.Deadline,
                    State = StudentWorkState.Feedback,
                    LatestSubmitted = feedbackResult,
                    LatestFeedback = feedbackResult,
                    SubmittedCount = 1,
                    Primary = new("View feedback", $"/Student/AssignmentResult?assignmentId={feedbackReady.Id}&resultId={feedbackResult.Id}", "bx-message-square-check")
                }
            }
        };
    }

    private static Assignment Assignment(Guid id, Class @class, string title, DateTime deadline)
    {
        var assignment = new Assignment
        {
            Id = id,
            Title = title,
            Type = AssignmentType.Homework,
            Status = AssignmentStatus.Active,
            Deadline = deadline,
            ClassId = @class.Id,
            TeacherId = TeacherId,
            Class = @class,
            Teacher = @class.Teacher,
            MaxAttempts = 2
        };
        @class.Assignments.Add(assignment);
        return assignment;
    }

    private static StudentResult Result(Guid id, Assignment assignment, int score, DateTime submittedAt)
        => new()
        {
            Id = id,
            AssignmentId = assignment.Id,
            Assignment = assignment,
            StudentId = SampleStudentId,
            Score = score,
            SubmittedAt = submittedAt,
            AttemptNumber = 1,
            IsSubmitted = true,
            GradingPending = score == 0
        };
}
