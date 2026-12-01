namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        private const int GroupAccountMoneyDataSize = GuidSize + 2 * sizeof(int);

        internal static byte[] GroupAccountSummaryRequest(Guid agent, Guid session, Guid groupId, Guid requestId, int intervalDays, int currentInterval)
        {
            return GroupAccountRequest(agent, session, groupId, requestId, intervalDays, currentInterval);
        }

        internal static byte[] GroupAccountDetailsRequest(Guid agent, Guid session, Guid groupId, Guid requestId, int intervalDays, int currentInterval)
        {
            return GroupAccountRequest(agent, session, groupId, requestId, intervalDays, currentInterval);
        }

        internal static byte[] GroupAccountTransactionsRequest(Guid agent, Guid session, Guid groupId, Guid requestId, int intervalDays, int currentInterval)
        {
            return GroupAccountRequest(agent, session, groupId, requestId, intervalDays, currentInterval);
        }

        internal static bool TryReadGroupAccountSummary(ReadOnlySpan<byte> body, out SimGroupAccountSummary summary)
        {
            summary = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var groupId) == false
                || reader.TryGuid(out var requestId) == false
                || reader.TryInt32(out var intervalDays) == false
                || reader.TryInt32(out var currentInterval) == false
                || reader.TryString8(out var startDate) == false
                || reader.TryInt32(out var balance) == false
                || reader.TryInt32(out var totalCredits) == false
                || reader.TryInt32(out var totalDebits) == false
                || reader.TryInt32(out var objectTaxCurrent) == false
                || reader.TryInt32(out var lightTaxCurrent) == false
                || reader.TryInt32(out var landTaxCurrent) == false
                || reader.TryInt32(out var groupTaxCurrent) == false
                || reader.TryInt32(out var parcelDirFeeCurrent) == false
                || reader.TryInt32(out var objectTaxEstimate) == false
                || reader.TryInt32(out var lightTaxEstimate) == false
                || reader.TryInt32(out var landTaxEstimate) == false
                || reader.TryInt32(out var groupTaxEstimate) == false
                || reader.TryInt32(out var parcelDirFeeEstimate) == false
                || reader.TryInt32(out var nonExemptMembers) == false
                || reader.TryString8(out var lastTaxDate) == false
                || reader.TryString8(out var taxDate) == false)
            {
                return false;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            summary = new SimGroupAccountSummary(
                agentId,
                groupId,
                requestId,
                intervalDays,
                currentInterval,
                startDate,
                balance,
                totalCredits,
                totalDebits,
                objectTaxCurrent,
                lightTaxCurrent,
                landTaxCurrent,
                groupTaxCurrent,
                parcelDirFeeCurrent,
                objectTaxEstimate,
                lightTaxEstimate,
                landTaxEstimate,
                groupTaxEstimate,
                parcelDirFeeEstimate,
                nonExemptMembers,
                lastTaxDate,
                taxDate);
            return true;
        }

        internal static bool TryReadGroupAccountDetails(ReadOnlySpan<byte> body, out SimGroupAccountDetails details)
        {
            details = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var groupId) == false
                || reader.TryGuid(out var requestId) == false
                || reader.TryInt32(out var intervalDays) == false
                || reader.TryInt32(out var currentInterval) == false
                || reader.TryString8(out var startDate) == false
                || reader.TryBlockCount(out var rowCount) == false)
            {
                return false;
            }

            var rows = new SimGroupAccountDetailRow[rowCount];
            for (var index = 0; index < rowCount; index++)
            {
                if (reader.TryString8(out var description) == false || reader.TryInt32(out var amount) == false)
                {
                    return false;
                }

                rows[index] = new SimGroupAccountDetailRow(description, amount);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            details = new SimGroupAccountDetails(agentId, groupId, requestId, intervalDays, currentInterval, startDate, Array.AsReadOnly(rows));
            return true;
        }

        internal static bool TryReadGroupAccountTransactions(ReadOnlySpan<byte> body, out SimGroupAccountTransactions transactions)
        {
            transactions = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var groupId) == false
                || reader.TryGuid(out var requestId) == false
                || reader.TryInt32(out var intervalDays) == false
                || reader.TryInt32(out var currentInterval) == false
                || reader.TryString8(out var startDate) == false
                || reader.TryBlockCount(out var rowCount) == false)
            {
                return false;
            }

            var rows = new SimGroupAccountTransactionRow[rowCount];
            for (var index = 0; index < rowCount; index++)
            {
                if (reader.TryString8(out var time) == false
                    || reader.TryString8(out var user) == false
                    || reader.TryInt32(out var type) == false
                    || reader.TryString8(out var item) == false
                    || reader.TryInt32(out var amount) == false)
                {
                    return false;
                }

                rows[index] = new SimGroupAccountTransactionRow(time, user, type, item, amount);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            transactions = new SimGroupAccountTransactions(agentId, groupId, requestId, intervalDays, currentInterval, startDate, Array.AsReadOnly(rows));
            return true;
        }

        private static byte[] GroupAccountRequest(Guid agent, Guid session, Guid groupId, Guid requestId, int intervalDays, int currentInterval)
        {
            var body = new byte[3 * GuidSize + GroupAccountMoneyDataSize];
            WriteGuid(body, agent);
            WriteGuid(body.AsSpan(GuidSize), session);
            WriteGuid(body.AsSpan(2 * GuidSize), groupId);
            var writer = new FieldWriter(body.AsSpan(3 * GuidSize));
            writer.Guid(requestId);
            writer.Int32(intervalDays);
            writer.Int32(currentInterval);
            return body;
        }
    }

    internal readonly record struct SimGroupAccountSummary(
        Guid AgentId,
        Guid GroupId,
        Guid RequestId,
        int IntervalDays,
        int CurrentInterval,
        string StartDate,
        int Balance,
        int TotalCredits,
        int TotalDebits,
        int ObjectTaxCurrent,
        int LightTaxCurrent,
        int LandTaxCurrent,
        int GroupTaxCurrent,
        int ParcelDirFeeCurrent,
        int ObjectTaxEstimate,
        int LightTaxEstimate,
        int LandTaxEstimate,
        int GroupTaxEstimate,
        int ParcelDirFeeEstimate,
        int NonExemptMembers,
        string LastTaxDate,
        string TaxDate);

    internal readonly record struct SimGroupAccountDetailRow(string Description, int Amount);

    internal readonly record struct SimGroupAccountDetails(Guid AgentId, Guid GroupId, Guid RequestId, int IntervalDays,
        int CurrentInterval, string StartDate, IReadOnlyList<SimGroupAccountDetailRow> Rows);

    internal readonly record struct SimGroupAccountTransactionRow(string Time, string User, int Type, string Item, int Amount);

    internal readonly record struct SimGroupAccountTransactions(Guid AgentId, Guid GroupId, Guid RequestId, int IntervalDays,
        int CurrentInterval, string StartDate, IReadOnlyList<SimGroupAccountTransactionRow> Rows);
}
