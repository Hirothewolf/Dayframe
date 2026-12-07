using System;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Engine.Scopes;
using FSO.SimAntics.Engine.Utils;

namespace FSO.SimAntics.Primitives
{
    /// <summary>Dayframe measurement aid: one TS1 Alter Budget call, handed to VMTS1Budget.TS1Trace when set.</summary>
    public class VMTS1BudgetTrace
    {
        public VMStackFrame Frame;
        public VMTransferFundsOperand Operand;
        /// <summary>The amount to take from the budget (negative = credit), after bit 0x02.</summary>
        public int Amount;
        public bool FreeMode;
        public int BudgetBefore, BudgetAfter;
        public VMPrimitiveExitCode Result;
    }

    //TS1 Alter Budget (C-BUDGET): scaled back, only the household funds and the budget globals (no expense ledger, no notification).
    public class VMTS1Budget : VMPrimitiveHandler
    {
        /// <summary>Dayframe measurement aid (TS1 only, set by probes).</summary>
        public static Action<VMTS1BudgetTrace> TS1Trace;

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMTransferFundsOperand)args;

            // C-BUDGET 2: the amount is a 16-bit variable sign-extended. Parameter and local indexes are checked against the counts the
            // routine declares (the original's frame bytes 7 and 6; FreeSO pads the arrays), error 8 outside.
            var scope = operand.GetAmountOwner();
            var data = (short)operand.AmountData;
            if (scope == VMVariableScope.Parameters)
            {
                int count = context.Args == null ? 0 : (context.Routine != null ? Math.Min(context.Routine.Arguments, context.Args.Length) : context.Args.Length);
                if (data < 0 || data >= count)
                    throw new VMSimAnticsError(VMSimAnticsError.VariableIndexOutOfRange, "Alter Budget: parameter " + data + " of " + count);
            }
            else if (scope == VMVariableScope.Local)
            {
                int count = context.Locals == null ? 0 : (context.Routine != null ? Math.Min(context.Routine.Locals, context.Locals.Length) : context.Locals.Length);
                if (data < 0 || data >= count)
                    throw new VMSimAnticsError(VMSimAnticsError.VariableIndexOutOfRange, "Alter Budget: local " + data + " of " + count);
            }
            int amount = VMMemory.GetVariable(context, scope, data);

            // C-BUDGET 3: expense category 0..8, else error 56 before the budget is touched
            if ((byte)operand.ExpenseType > 8)
                throw new VMSimAnticsError(VMSimAnticsError.BadExpenseCategory, "Alter Budget: expense category " + (byte)operand.ExpenseType);

            // C-BUDGET 5: bit 0x02 SET = credit (the amount is added), CLEAR = debit. (The flag is named Subtract here, TS1 is inverted.)
            if ((operand.Flags & VMTransferFundsFlags.Subtract) > 0) amount = unchecked(-amount);

            // C-BUDGET 4 + BUDGET-globals B1/B2: the budget is read through the lot state (999,999 with global 32 == 1; the family funds, or
            // 0 on a lot without a family, otherwise) and changed only by AlterBudget, which writes globals 14/13 in the same step.
            var vm = context.VM;
            var lot = vm.TS1State;
            bool freeMode = vm.GetGlobalValue(32) == 1;
            int oldBudget = lot.GetBudget(vm);
            int newBudget = oldBudget;
            VMPrimitiveExitCode result;

            // C-BUDGET 6: a debit (amount >= 0) of more than the budget is refused before anything changes; a credit cannot fail
            if (amount >= 0 && oldBudget < amount) result = VMPrimitiveExitCode.GOTO_FALSE;
            else
            {
                result = VMPrimitiveExitCode.GOTO_TRUE;
                // C-BUDGET 7: unless JustTest the funds change (nothing changes in free mode)
                if ((operand.Flags & VMTransferFundsFlags.JustTest) == 0)
                {
                    lot.AlterBudget(vm, amount, "Alter Budget");
                    newBudget = lot.GetBudget(vm);
                }
            }

            TS1Trace?.Invoke(new VMTS1BudgetTrace { Frame = context, Operand = operand, Amount = amount, FreeMode = freeMode, BudgetBefore = oldBudget, BudgetAfter = newBudget, Result = result });
            return result;
        }
    }
}
