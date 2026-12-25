using log4net;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Telegram.Messaging.CallbackHandlers;
using Telegram.Messaging.Messaging;
using Telegram.Messaging.Types;
using Utilities.String.Json.Extentions;

namespace Telegram.Messaging.Db
{
	public class Question
	{
		readonly static ILog log = LogManager.GetLogger(typeof(Question));
		public int SurveyId { get; set; }
		public Survey Survey { get; set; }
		public int Id { get; set; }
		public FieldTypes FieldTypeId { get; set; }
		public bool PickOnlyDefaultAnswers { get; set; }
		public bool IsCompleted { get; set; }
		public bool IsMandatory { get; set; }
		public bool ExpectsCommand { get; set; }
		public DateTime CreatedUtc { get; set; }
		public string QuestionText { get; set; }
		public int InternalId { get; set; }
		public string? FollowUp { get; set; }
		public bool? DisableWebPagePreview { get; set; }
		public int MaxButtonsPerRow { get; set; }
		[StringLength(10)]
		public string? FollowUpSeparator { get; set; }
		public string? Answers
		{
			get { return _telegramAnswers.Count > 0 ? JsonConvert.SerializeObject(_telegramAnswers) : null; }
			set
			{
				_telegramAnswers = JsonConvertExt.DeserializeObject<List<TelegramAnswer>>(value) ?? _telegramAnswers;
				_telegramAnswers.ForEach(x => x.AnsweredQuestion = this);
			}
		}
		public string? Constraints
		{
			get { return TelegramConstraints.Count > 0 ? JsonConvertExt.SerializeIgnoreAndPopulate(TelegramConstraints) : null; }
			set { TelegramConstraints = JsonConvertExt.DeserializeObject<List<TelegramConstraint>>(value) ?? TelegramConstraints; }
		}
		public string? DefaultAnswers
		{
			get { return _defaultAnswersList.Count > 0 ? JsonConvertExt.SerializeIgnoreAndPopulate(_defaultAnswersList) : null; }
			set { _defaultAnswersList = JsonConvertExt.DeserializeObject<List<TelegramChoice>>(value) ?? _defaultAnswersList; }
		}
		Type _callbackHandler;
		/// <summary>
		/// This type will be instanciated and events called accordignly on the target.
		/// When used in a MessageManager, only one target object will be created, so information set in the target object will be persistent between calls.
		/// This property is not related to OnEvent, but target objects are the same
		/// </summary>
		[NotMapped]
		public Type CallbackHandler
		{
			get => _callbackHandler;
			set
			{
				if (value == null) { _callbackHandler = null; return; }
				if (value.IsSubclassOf(typeof(QuestionAnswerCallbackHandler)) == false)
					throw new Exception($"{value} is not a subclass of {typeof(QuestionAnswerCallbackHandler).Name}");
				_callbackHandler = value;
			}
		}

		/// <summary>
		/// Resolves a persisted type name against the assemblies already loaded in the appdomain only:
		/// these values come from the db, and a hostile value must not be able to trigger the load
		/// of an arbitrary assembly from disk
		/// </summary>
		static Type? ResolvePersistedType(string assemblyQualifiedName)
		{
			if (string.IsNullOrWhiteSpace(assemblyQualifiedName)) return null;
			return Type.GetType(assemblyQualifiedName,
				asmName => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == asmName.Name),
				null, false);
		}

		/// <summary>
		/// A string representation of CallbackHandler
		/// </summary>
		public string? CallbackHandlerAssemblyName
		{
			get
			{
				if (_callbackHandler == null) return null;
				var assmb = _callbackHandler.AssemblyQualifiedName;
				return assmb;
			}
			set
			{
				if (string.IsNullOrWhiteSpace(value))
				{
					_callbackHandler = null;
					return;
				}
				Type? t = ResolvePersistedType(value);
				if (t == null || t.IsSubclassOf(typeof(QuestionAnswerCallbackHandler)) == false)
					throw new Exception($"Type {t} was not found or it is not a subclass of {typeof(QuestionAnswerCallbackHandler).Name}");
				_callbackHandler = t;
			}
		}

		AsyncEventHandler<MessagingEventArgs> _onEventAsync;
		/// <summary>
		/// The action to call when there is an event associated to this question.
		/// The target object must be of type <see cref="IQuestionAnswerCallbackHandler"/>, otherwise the action should refer a static method
		/// When used in a MessageManager, only one target object will be created, so information set in the target object will be persistent between calls.
		/// This property is not related to CallbackHandler, but target objects are the same
		/// Do not add multiple methods with +=, only the last one will be triggered
		/// The target object is not guaranteed to be persistent after serialization and deserialization. 
		/// Use <see cref="MessageManager.GetHandler(Type)"/> to persist the target
		/// The target method MUST be public
		/// </summary>
		[NotMapped]
		public AsyncEventHandler<MessagingEventArgs> OnEventAsync
		{
			get => _onEventAsync;
			set
			{
				if (value == null) { _onEventAsync = null; return; }
				if (value.Target != null && typeof(IQuestionAnswerCallbackHandler).IsAssignableFrom(value.Target.GetType()) == false)
					throw new ArgumentException($"OnEvent target must implement interface {nameof(IQuestionAnswerCallbackHandler)}");
				_onEventAsync = value;
			}
		}

		/// <summary>
		/// A string representation of OnEvent
		/// </summary>
		public string? MethodNameOnEvent
		{
			get
			{
				if (_onEventAsync == null) return null;
				return _onEventAsync.Method.DeclaringType?.AssemblyQualifiedName + "`" + _onEventAsync.Method.IsStatic + "`" + _onEventAsync.Method.Name;
			}
			set
			{
				if (string.IsNullOrWhiteSpace(value))
				{
					_onEventAsync = null;
					return;
				}
				string[] typeAndMethod = value.Split(new char[] { '`' });
				if (typeAndMethod.Length != 3) return;

				Type? t = ResolvePersistedType(typeAndMethod[0]);
				if (t == null) return;

				bool isStatic = bool.Parse(typeAndMethod[1]);

				string method = typeAndMethod[2];
				if (string.IsNullOrWhiteSpace(method)) return;

				try
				{
					if (isStatic)
					{
						_onEventAsync = (AsyncEventHandler<MessagingEventArgs>)Delegate.CreateDelegate(typeof(AsyncEventHandler<MessagingEventArgs>), t, method, true);
					}
					else
					{
						// never instantiate a persisted type that is not one of our handlers: the value comes
						// from the db and Activator.CreateInstance would run an arbitrary constructor
						if (typeof(IQuestionAnswerCallbackHandler).IsAssignableFrom(t) == false)
						{
							log.Debug($"QID: {Id} - {value} - persisted OnEvent target type {t} does not implement {nameof(IQuestionAnswerCallbackHandler)}, skipping");
							return;
						}

						/// <summary>
						/// this dummy callback handler is used as a dummy target for the OnEventAsync when a static method is not used
						/// this happens because when a question is serialized and then deserialized, the original target-object reference is lost.
						/// What will happen is that the question is created and the dummy target assigned to the OnEventAsync; when the MessageManager
						/// will invoke the events, it will replace the dummy target with the persisted target maintained by MessageManager
						/// </summary>
						object dummy = Activator.CreateInstance(t);
						_onEventAsync = (AsyncEventHandler<MessagingEventArgs>)Delegate.CreateDelegate(typeof(AsyncEventHandler<MessagingEventArgs>), dummy, method);
					}
				}
				catch (Exception ex)
				{
					log.Debug($"QID: {Id} - {value} - Error creating delegate OnEvent. If target method changed from static to non-static, or the method was renamed, it is normal. - {QuestionText} ", ex);
				}
			}
		}

		List<TelegramChoice> _defaultAnswersList;
		[NotMapped]
		public TelegramChoice[] DefaultAnswersList
		{
			get => _defaultAnswersList.ToArray();
			//private set => _defaultAnswersList = value != null? : _defaultAnswersList ;
		}
		[NotMapped]
		public TelegramAnswer? LastAnswer { get { return _telegramAnswers.Count == 0 ? null : _telegramAnswers[_telegramAnswers.Count - 1]; } }
		[NotMapped]
		public TelegramAnswer[] TelegramAnswers { get => _telegramAnswers.ToArray(); }
		List<TelegramAnswer> _telegramAnswers;
		[NotMapped]
		public List<TelegramConstraint> TelegramConstraints { get; set; }

		public string? ImageUrl { get; set; }

		//static Question()
		//{
		//	try
		//	{
		//		dummy = new QuestionAnswerCallbackHandler(new MessageManager(null, null));
		//	}
		//	catch (Exception e)
		//	{ 
		//	}

		//}

		public Question()
		{
			CreatedUtc = DateTime.UtcNow;
			_telegramAnswers = new List<TelegramAnswer>();
			TelegramConstraints = new List<TelegramConstraint>();
			_defaultAnswersList = new List<TelegramChoice>();
			FieldTypeId = FieldTypes.None;// -1;
		}

		public Question(int internalId) : this()
		{
			InternalId = internalId;
		}

		public void DeriveConstraintFromFieldType()
		{
			TelegramConstraints.Clear();
			if (FieldTypeId == FieldTypes.None) return;
			if (TelegramConstraints.Where(x => x.Type == FieldTypeId).Count() == 0)
				TelegramConstraints.Add(TelegramConstraint.FromTypeId((FieldTypes)FieldTypeId));
		}

		/// <summary>
		/// Adds an answer to the answers of this questions. 
		/// If the passed string is a json-serialized TelegramChoice, it will be treated as such.
		/// Constraints are enforced before adding it to the list and IsCompleted is set to the EnforceConstraints result
		/// </summary>
		/// <param name="answer">The simple answer or a json-serialized TelegramChoice</param>
		/// <returns></returns>
		//public TelegramAnswer AddAnswer(string answer)
		//{
		//	TelegramChoice choice = JsonConvertExt.DeserializeObject<TelegramChoice>(answer);
		//	TelegramAnswer telegramAnswer;
		//	if (choice != null)
		//		telegramAnswer = new TelegramAnswer(this, choice);
		//	else
		//		telegramAnswer = new TelegramAnswer(this, answer);
		//	_telegramAnswers.Add(telegramAnswer);
		//	IsCompleted = telegramAnswer.EnforceConstraints();
		//	return telegramAnswer;
		//}

		/// <summary>
		/// Adds an answer to the answers of this questions. 
		/// Constraints are enforced before adding it to the list and IsCompleted is set to the EnforceConstraints result
		/// </summary>
		//public TelegramAnswer AddAnswer(TelegramChoice choice)
		//{
		//	TelegramAnswer telegramAnswer = new TelegramAnswer(this, choice);
		//	telegramAnswer.EnforceConstraints();
		//	_telegramAnswers.Add(telegramAnswer);
		//	IsCompleted = telegramAnswer.EnforceConstraints();
		//	return telegramAnswer;
		//}

		/// <summary>
		/// Adds an answer to the answers of this questions. If the answer.Question != null or this questions contains already this answer, null will be returned.
		/// Constraints are enforced before adding it to the list and IsCompleted is set to the EnforceConstraints result
		/// </summary>
		public TelegramAnswer? AddAnswer(TelegramAnswer answer)
		{
			if (answer == null || answer.AnsweredQuestion != this) return null;

			answer.EnforceConstraints();
			if (_telegramAnswers.Contains(answer)) return null;
			_telegramAnswers.Add(answer);
			IsCompleted = answer.EnforceConstraints();
			return answer;
		}

		/// <summary>
		/// Updates this Question to the DB
		/// </summary> 
		/// <returns></returns>
		public async Task SaveAsync()
		{
			using var db = new MessagingDb();
			try
			{
				// do not use Attach here: it traverses Survey -> Survey.Questions and would also insert
				// sibling questions still having Id == 0, racing with UpdateSurvey(true) on their identity
				db.Entry(this).State = Id == 0 ? EntityState.Added : EntityState.Modified;
				int k = await db.SaveChangesAsync().ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				log.Error($"Error updating Question {this}", ex);
			}
		}

		internal async Task Delete()
		{
			using var db = new MessagingDb();
			try
			{
				db.Entry(this).State = EntityState.Deleted;
				db.Questions.Remove(this);
				await db.SaveChangesAsync().ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				log.Error($"Error deleting Question {this}", ex);
			}
		}

		public override string ToString()
		{
			return $"{Id}|{InternalId}|{SurveyId}|{FieldTypeId}|{IsCompleted}|{IsMandatory}|{ExpectsCommand}|{QuestionText}|{FollowUp}";
		}

		public void AddDefaultAnswer(string value, string? label = null)
		{
			if (string.IsNullOrWhiteSpace(value))
				return;
			if (label == null) label = value;
			AddDefaultAnswer(new TelegramChoice(label, value));
		}

		public void AddDefaultAnswers(string[] defAnswers)
		{
			if (defAnswers == null) return;
			foreach (string s in defAnswers)
				if (string.IsNullOrWhiteSpace(s))
					continue;
				else
					AddDefaultAnswer(new TelegramChoice(s, s));
		}

		/// <summary>
		/// Adds a list of default answers and checks that all of them respect the constraints
		/// </summary>
		/// <param name="defAnswers"></param>
		public void AddDefaultAnswers(List<TelegramChoice> defAnswers)
		{
			if (defAnswers == null) return;

			defAnswers.ForEach(answer =>
			{
				TelegramConstraints.ForEach(constraint =>
					{
						if (answer != TelegramChoice._NewKeyboardLine && answer.IsSystemChoice == false && constraint.Validate(answer.Value) == false)
							log.Debug($"Choice {answer.Value} is not valid for this question {QuestionText}, type:{FieldTypeId}");
					}
				);
				_defaultAnswersList.Add(answer);
			});
		}

		/// <summary>
		/// Adds a default answer and checks that it respects the constraints
		/// </summary>
		/// <param name="defAnswers"></param>
		public void AddDefaultAnswer(TelegramChoice answer)
		{
			if (answer == null) return;

			foreach (var constraint in TelegramConstraints)
				if (Uri.TryCreate(answer.Value, UriKind.Absolute, out _) == false && answer != TelegramChoice._NewKeyboardLine && answer.IsSystemChoice == false && constraint.Validate(answer.Value) == false)
				{
					//log.Debug($"Choice {answer.Value} is not valid for this question {QuestionText}, type:{FieldTypeId}");
					return;
				}
			_defaultAnswersList.Add(answer);
		}

		public void UpdateDefaultAnswerLabel(string value, string label)
		{
			var da = _defaultAnswersList.Where(x => x.Value == value).FirstOrDefault();
			if (da == null) return;
			da.Label = label;
		}

		public void RemoveDefaultAnswer(TelegramChoice answer)
		{
			_defaultAnswersList.Remove(answer);
		}

		public void RemoveDefaultAnswer(string havingValue)
		{
			_defaultAnswersList.RemoveAll(x => x.Value == havingValue);
		}

		/// <summary>
		/// 
		/// </summary>
		/// <param name="keepSystemChoices">True whether to keep back,cancel,skip and all the other system buttons specified when adding the question</param>
		public void ClearDefaultAnswersList(bool keepSystemChoices = false)
		{
			if (keepSystemChoices == false)
				_defaultAnswersList.Clear();
			else
				_defaultAnswersList.RemoveAll(x => x.IsSystemChoice == false);
		}

		/// <summary>
		/// For each survey of the user, the id of its last question (null when it has none): the highest is the latest question
		/// asked to the user. It starts from the user on purpose. Written as "the questions, newest first, whose
		/// survey is the user's", SQL Server may read the questions of everybody backwards until it meets one of the user:
		/// 2.3 s for a user without surveys (1.9 million questions, 2026-12-24), up to 6 s in a red-envelope drop.
		/// Keep the Max: with OrderByDescending and Take(1), EF numbers the questions of everybody (ROW_NUMBER) first.
		/// </summary>
		static IQueryable<int?> LastQuestionIds(MessagingDb db, long tid)
			=> db.Surveys.Where(s => s.TelegramUserId == tid)
				.Select(s => db.Questions.Where(q => q.SurveyId == s.Id).Max(q => (int?)q.Id));

		/// <summary>
		/// Get the latest question asked to the user, even if the question expired
		/// </summary>
		/// <param name="tid"></param>
		/// <returns></returns>
		public static async Task<Question?> GetMostRecentAsync(long tid)
		{
			try
			{
				using (var db = new MessagingDb())
				{
					int? id = await LastQuestionIds(db, tid).MaxAsync().ConfigureAwait(false);
					if (id == null) return null;
					return await db.Questions.AsNoTracking().Include(x => x.Survey).FirstOrDefaultAsync(x => x.Id == id).ConfigureAwait(false);
				}
			}
			catch (Exception e)
			{
				log.Error($"error getting the most recent question for {tid}", e);
				return null;
			}
		}

		/// <summary>
		/// Get the latest question asked to the user, even if the question expired
		/// </summary>
		/// <param name="tid"></param>
		/// <returns></returns>
		public static Question? GetMostRecent(long tid)
		{
			try
			{
				using (var db = new MessagingDb())
				{
					int? id = LastQuestionIds(db, tid).Max();
					if (id == null) return null;
					return db.Questions.AsNoTracking().Include(x => x.Survey).FirstOrDefault(x => x.Id == id);
				}
			}
			catch (Exception e)
			{
				log.Error($"error getting the most recent question for {tid}", e);
				return null;
			}
		}
	}
}
