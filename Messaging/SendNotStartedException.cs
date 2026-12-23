namespace Telegram.Messaging.Messaging
{
	/// <summary>
	/// <see cref="MessageManager.SendMessageOrThrowAsync"/> was cancelled while it waited for the user's turn (another send to
	/// the same user): the message never reached Telegram, so it was certainly not sent. An <see cref="OperationCanceledException"/>
	/// like any other cancellation, for the callers that do not tell them apart
	/// </summary>
	public class SendNotStartedException : OperationCanceledException
	{
		public SendNotStartedException(OperationCanceledException inner, CancellationToken cancellationToken)
			: base("The send was cancelled while it waited for the user's turn: it never reached Telegram", inner, cancellationToken) { }
	}
}
