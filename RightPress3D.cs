namespace Terrarium3D
{
    // One press of the right button is one interaction, like vanilla. Only building repeats while it is
    // held, and a press that opened or switched something never goes on to place a block, or the reverse.
    internal struct RightPress3D
    {
        private bool _interacted, _placed;

        public readonly bool CanInteract => !_interacted && !_placed;
        public readonly bool CanPlace => !_interacted;

        public void Track(bool pressed)
        {
            if (!pressed)
                _interacted = _placed = false;
        }

        public void Interacted() => _interacted = true;
        public void Placed() => _placed = true;
    }
}
