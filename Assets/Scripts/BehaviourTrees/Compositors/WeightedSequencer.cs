using System;
using System.Collections.Generic;
using UnityEngine;

class WeightedSequencer : BehaviourTask
{
    private readonly WeightedSelector.WeightedTask[] weightedTasks;
    private readonly Func<Blackboard.ObjectiveTypes, float> weightProvider;

    public WeightedSequencer(params WeightedSelector.WeightedTask[] tasks)
    {
        weightedTasks = tasks;
        weightProvider = null;
        children = new BehaviourTask[tasks.Length];
        for (int i = 0; i < tasks.Length; i++)
            children[i] = tasks[i].task;
    }

    public WeightedSequencer(
        Func<Blackboard.ObjectiveTypes, float> weightProvider,
        params WeightedSelector.WeightedTask[] tasks)
    {
        weightedTasks = tasks;
        this.weightProvider = weightProvider;
        children = new BehaviourTask[tasks.Length];
        for (int i = 0; i < tasks.Length; i++)
            children[i] = tasks[i].task;
    }

    private float GetWeight(WeightedSelector.WeightedTask candidate)
    {
        if (candidate.weight >= 0f)
            return Mathf.Max(0f, candidate.weight);
        if (weightProvider != null)
            return Mathf.Max(0f, weightProvider(candidate.objective));
        return Mathf.Max(0f, blackboard == null
            ? 1f
            : blackboard.GetObjectiveWeight(candidate.objective));
    }

    public override TerminationType Run()
    {
        if (weightedTasks == null || weightedTasks.Length == 0)
            return TerminationType.SUCCESS;

        List<int> remaining = new List<int>(weightedTasks.Length);
        for (int i = 0; i < weightedTasks.Length; i++)
            remaining.Add(i);

        while (remaining.Count > 0)
        {
            int chosenListIndex = WeightedSelector.ChooseWeightedIndex(
                remaining,
                weightedTasks,
                GetWeight);
            WeightedSelector.WeightedTask selected =
                weightedTasks[remaining[chosenListIndex]];
            remaining.RemoveAt(chosenListIndex);
            if (selected.task == null)
                continue;
            if (selected.task.Run() == TerminationType.FAILURE)
                return TerminationType.FAILURE;
        }

        return TerminationType.SUCCESS;
    }
}